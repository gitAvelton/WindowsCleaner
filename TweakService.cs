using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WindowsCleaner
{
    /// <summary>Was nach einer Änderung nötig ist, damit sie sichtbar wird.</summary>
    public enum TweakRestart { None, Explorer, SignIn }

    /// <summary>
    /// Wen Windows nach einer Änderung informieren muss. Nur das Nötige: "Desktop" lädt alle Desktopsymbole neu
    /// und ist deshalb nur für Einstellungen gedacht, die man dort auch sieht.
    /// </summary>
    [Flags]
    public enum TweakNotify { None = 0, Taskbar = 1, Desktop = 2, ExplorerWindows = 4, Policy = 8 }

    /// <summary>Ein-/Aus-Anpassung (Schalter).</summary>
    public sealed class ToggleTweak
    {
        public required string Id { get; init; }
        public required string Group { get; init; }
        public required string Glyph { get; init; }
        public required Func<bool> Get { get; init; }
        public required Action<bool> Set { get; init; }
        /// <summary>Zustand bei einem frisch installierten Windows 11.</summary>
        public required bool Default { get; init; }
        public TweakRestart Restart { get; init; } = TweakRestart.None;
        /// <summary>Neue Explorer-Fenster zeigen die Änderung sofort; ein Neustart ist nur nötig, wenn gerade welche offen sind.</summary>
        public bool OnlyForOpenWindows { get; init; }
        /// <summary>Schreibt nach HKLM – braucht Adminrechte (UAC).</summary>
        public bool NeedsAdmin { get; init; }
        /// <summary>Muss vor dem Umschalten eine Sperre mit Adminrechten entfernt werden (Richtlinie)?</summary>
        public Func<bool, bool>? IsBlocked { get; init; }
        /// <summary>Entfernt diese Sperre (läuft mit Adminrechten); danach wird das Startmenü neu geladen.</summary>
        public Action? Unblock { get; init; }
        public Func<bool>? Available { get; init; }
        public TweakNotify Notify { get; init; }
        /// <summary>Hat der Schalter auf diesem PC gerade keine Wirkung? Dann der Textschlüssel mit dem Grund, sonst null.</summary>
        public Func<string?>? NoEffect { get; init; }
    }

    public sealed record TweakChoice(string Value, string Label, bool SeparatorBefore = false, string? ToolTip = null);

    /// <summary>Auswahl-Anpassung (Dropdown).</summary>
    public sealed class ChoiceTweak
    {
        public required string Id { get; init; }
        public required string Group { get; init; }
        public required string Glyph { get; init; }
        public required Func<IReadOnlyList<TweakChoice>> Choices { get; init; }
        public required Func<string> Get { get; init; }
        public required Action<string> Set { get; init; }
        public required string Default { get; init; }
        public TweakRestart Restart { get; init; } = TweakRestart.None;
    }

    /// <summary>
    /// Kleine Windows-Anpassungen. Alles im Benutzerbereich (HKCU), außer dem
    /// Verknüpfungspfeil (HKLM) und den Richtlinien (Websuche), die Adminrechte (UAC) brauchen. Jede Anpassung kennt den Windows-Standard,
    /// damit sich eine Gruppe zurücksetzen lässt.
    /// </summary>
    public static class TweakService
    {
        public const string ElevatedArgument = "--apply-tweak";

        public const string GroupDesktop = "Desktop";
        public const string GroupExplorer = "Explorer";
        public const string GroupTaskbar = "Taskbar";
        public const string GroupStart = "Start";
        public const string GroupSystem = "System";
        public const string GroupPrivacy = "Privacy";

        public static readonly string[] Groups = { GroupDesktop, GroupExplorer, GroupTaskbar, GroupStart, GroupSystem, GroupPrivacy };

        private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        private const string HideDesktopIcons = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
        private const string ClsidThisPc = "{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        private const string ClsidRecycleBin = "{645FF040-5081-101B-9F08-00AA002F954E}";
        private const string ClsidHome = "{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
        private const string ClsidGallery = "{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";
        private const string ClsidOneDrive = "{018D5C66-4533-4307-9B53-224DE2ED1FE6}";
        private const string ClassicMenuKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
        private const string ShellIcons = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons";
        private const string ExplorerLaunchKey = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}";
        private const string StartKey = @"Software\Microsoft\Windows\CurrentVersion\Start";
        private const string FlyoutMenu = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FlyoutMenuSettings";
        private const string GameDvrKey = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
        private const string ContentDelivery = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

        // ------------------------------------------------------------------
        // Registry-Helfer
        // ------------------------------------------------------------------

        private static int? GetDword(RegistryKey root, string path, string name)
        {
            try
            {
                using var key = root.OpenSubKey(path);
                return key?.GetValue(name) switch
                {
                    int i => i,
                    string s when int.TryParse(s, out int parsed) => parsed,
                    _ => null
                };
            }
            catch
            {
                return null;
            }
        }

        private static void SetDword(RegistryKey root, string path, string name, int value)
        {
            using var key = root.CreateSubKey(path);
            key.SetValue(name, value, RegistryValueKind.DWord);
        }

        private static string? GetString(RegistryKey root, string path, string name)
        {
            try
            {
                using var key = root.OpenSubKey(path);
                return key?.GetValue(name) as string;
            }
            catch
            {
                return null;
            }
        }

        private static void SetString(RegistryKey root, string path, string name, string value)
        {
            using var key = root.CreateSubKey(path);
            key.SetValue(name, value, RegistryValueKind.String);
        }

        private static void DeleteValue(RegistryKey root, string path, string name)
        {
            using var key = root.OpenSubKey(path, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }

        private static bool KeyExists(RegistryKey root, string path)
        {
            try
            {
                using var key = root.OpenSubKey(path);
                return key != null;
            }
            catch
            {
                return false;
            }
        }

        private static RegistryKey HKCU => Registry.CurrentUser;

        /// <summary>
        /// Benutzerzweig für Richtlinien. Im erhöhten Hilfsaufruf der Zweig des Nutzers, der die App
        /// bedient – bei Standardkonten läuft die Erhöhung unter einem anderen (Admin-)Konto.
        /// </summary>
        private static RegistryKey UserHive => _elevatedForSid == null
            ? HKCU
            : Registry.Users.OpenSubKey(_elevatedForSid, writable: true) ?? throw new InvalidOperationException("Benutzerzweig nicht geladen");
        private static string? _elevatedForSid;

        // Richtlinien darf ein normaler Nutzer nur lesen, auch unter HKCU.
        private const string ExplorerPolicies = @"Software\Policies\Microsoft\Windows\Explorer";

        private const string OldExplorerPolicies = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

        /// <summary>Sperrt eine Richtlinie diesen Wert (z. B. gesetzt durch andere Tuning-Programme)?</summary>
        private static bool IsPolicySet(string path, string name) =>
            GetDword(HKCU, path, name) == 1 || GetDword(Registry.LocalMachine, path, name) == 1;

        private static void RemovePolicy(string path, string name)
        {
            DeleteValue(UserHive, path, name);
            DeleteValue(Registry.LocalMachine, path, name);
        }

        /// <summary>Ganzer Bereich "Empfohlen/Aktuell" im Startmenü ausgeblendet?</summary>
        private static bool IsRecommendedSectionHidden() => IsPolicySet(ExplorerPolicies, "HideRecommendedSection");

        /// <summary>
        /// Inhalte im Bereich "Empfohlen/Aktuell". Die Schalter wirken sofort und ohne Adminrechte. Nur wenn eine
        /// Richtlinie sie sperrt, sind beim Einschalten einmal Adminrechte und ein Neustart des Startmenüs nötig.
        /// </summary>
        private static ToggleTweak StartSectionTweak(string id, string glyph, Func<bool> get, Action<bool> set, string? policy = null) => new()
        {
            Id = id,
            Group = GroupStart,
            Glyph = glyph,
            Default = true,
            IsBlocked = on => on && (IsRecommendedSectionHidden() || (policy != null && IsPolicySet(OldExplorerPolicies, policy))),
            Unblock = () =>
            {
                RemovePolicy(ExplorerPolicies, "HideRecommendedSection");
                if (policy != null) RemovePolicy(OldExplorerPolicies, policy);
            },
            Get = () => get() && !IsRecommendedSectionHidden() && (policy == null || !IsPolicySet(OldExplorerPolicies, policy)),
            Set = set
        };

        /// <summary>Startmenü neu laden (liest Richtlinien nur beim Start). Windows startet es sofort wieder; Explorer und Fenster bleiben.</summary>
        private static void RestartStartMenu()
        {
            using var own = Process.GetCurrentProcess();
            foreach (var process in Process.GetProcessesByName("StartMenuExperienceHost"))
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId == own.SessionId) process.Kill();
                    }
                    catch (Exception ex)
                    {
                        App.LogError("Startmenü neu laden", ex);
                    }
                }
            }
        }
        private static ToggleTweak AdvancedFlag(string id, string group, string glyph, string name,
            int onValue, int offValue, bool defaultOn, TweakRestart restart = TweakRestart.None, TweakNotify notify = TweakNotify.Taskbar) => new()
        {
            Id = id,
            Group = group,
            Glyph = glyph,
            Default = defaultOn,
            Restart = restart,
            Notify = notify,
            Get = () => (GetDword(HKCU, Advanced, name) ?? (defaultOn ? onValue : offValue)) == onValue,
            Set = on => SetDword(HKCU, Advanced, name, on ? onValue : offValue)
        };

        /// <summary>Startseite, Galerie, OneDrive im Navigationsbereich (System.IsPinnedToNameSpaceTree).</summary>
        private static ToggleTweak NavPinned(string id, string clsid, string glyph, Func<bool>? available = null) => new()
        {
            Id = id,
            Group = GroupExplorer,
            Glyph = glyph,
            Default = true,
            Restart = TweakRestart.Explorer,
            OnlyForOpenWindows = true,
            Available = available,
            Notify = TweakNotify.ExplorerWindows,
            Get = () => (GetDword(HKCU, $@"Software\Classes\CLSID\{clsid}", "System.IsPinnedToNameSpaceTree") ?? 1) != 0,
            Set = on => SetDword(HKCU, $@"Software\Classes\CLSID\{clsid}", "System.IsPinnedToNameSpaceTree", on ? 1 : 0)
        };

        private static ToggleTweak DesktopIcon(string id, string clsid, string glyph, bool defaultOn) => new()
        {
            Id = id,
            Group = GroupDesktop,
            Glyph = glyph,
            Default = defaultOn,
            Notify = TweakNotify.Desktop,
            Get = () => (GetDword(HKCU, HideDesktopIcons, clsid) ?? (defaultOn ? 0 : 1)) == 0,
            Set = on => SetDword(HKCU, HideDesktopIcons, clsid, on ? 0 : 1)
        };

        // ------------------------------------------------------------------
        // Alle Anpassungen
        // ------------------------------------------------------------------

        public static IReadOnlyList<ToggleTweak> Toggles { get; } = new List<ToggleTweak>
        {
            // ---------- Desktop ----------
            DesktopIcon("ThisPc", ClsidThisPc, "", defaultOn: false),
            DesktopIcon("RecycleBin", ClsidRecycleBin, "", defaultOn: true),
            new()
            {
                Id = "ShortcutArrow",
                Group = GroupDesktop,
                Glyph = "",
                Default = true,
                NeedsAdmin = true,
                Restart = TweakRestart.Explorer,
                Notify = TweakNotify.Desktop,
                Get = () => GetString(Registry.LocalMachine, ShellIcons, "29") is not { Length: > 0 },
                Set = on =>
                {
                    if (on)
                        DeleteValue(Registry.LocalMachine, ShellIcons, "29");
                    else
                        SetString(Registry.LocalMachine, ShellIcons, "29", BlankIconPath());
                }
            },
            AdvancedFlag("ShowDesktop", GroupDesktop, "", "TaskbarSd", 1, 0, defaultOn: true),
            AdvancedFlag("Shake", GroupDesktop, "", "DisallowShaking", 0, 1, defaultOn: false),
            new()
            {
                Id = "ClassicContextMenu",
                Group = GroupDesktop,
                Glyph = "\uE8B0",
                Default = false,
                Restart = TweakRestart.Explorer,
                Get = () => KeyExists(HKCU, ClassicMenuKey + @"\InprocServer32"),
                Set = on =>
                {
                    if (on)
                    {
                        using var key = HKCU.CreateSubKey(ClassicMenuKey + @"\InprocServer32");
                        key.SetValue("", "", RegistryValueKind.String);
                    }
                    else
                    {
                        HKCU.DeleteSubKeyTree(ClassicMenuKey, throwOnMissingSubKey: false);
                    }
                }
            },

            // ---------- Explorer ----------
            AdvancedFlag("FileExtensions", GroupExplorer, "", "HideFileExt", 0, 1, defaultOn: false,
                notify: TweakNotify.Desktop | TweakNotify.ExplorerWindows),
            AdvancedFlag("HiddenFiles", GroupExplorer, "", "Hidden", 1, 2, defaultOn: false,
                notify: TweakNotify.Desktop | TweakNotify.ExplorerWindows),
            new()
            {
                Id = "RecycleBinNav",
                Group = GroupExplorer,
                Glyph = "",
                Default = false,
                Restart = TweakRestart.Explorer,
                OnlyForOpenWindows = true,
                Notify = TweakNotify.ExplorerWindows,
                // Eigener Eintrag "Papierkorb" im Navigationsbereich (unter "Dieser PC"),
                // wie bei Startseite/Galerie über System.IsPinnedToNameSpaceTree.
                Get = () => GetDword(HKCU, $@"Software\Classes\CLSID\{ClsidRecycleBin}", "System.IsPinnedToNameSpaceTree") == 1,
                Set = on =>
                {
                    string path = $@"Software\Classes\CLSID\{ClsidRecycleBin}";
                    if (on)
                    {
                        SetDword(HKCU, path, "System.IsPinnedToNameSpaceTree", 1);
                    }
                    else
                    {
                        using (var key = HKCU.OpenSubKey(path, writable: true))
                            key?.DeleteValue("System.IsPinnedToNameSpaceTree", throwOnMissingValue: false);
                        using (var key = HKCU.OpenSubKey(path))
                            if (key != null && key.ValueCount == 0 && key.SubKeyCount == 0)
                                HKCU.DeleteSubKey(path, throwOnMissingSubKey: false);
                    }
                    // Alte Variante (Papierkorb innerhalb von "Dieser PC") aufräumen
                    HKCU.DeleteSubKeyTree($@"Software\Microsoft\Windows\CurrentVersion\Explorer\MyComputer\NameSpace\{ClsidRecycleBin}", throwOnMissingSubKey: false);
                }
            },
            NavPinned("HomeNav", ClsidHome, ""),
            NavPinned("GalleryNav", ClsidGallery, ""),
            NavPinned("OneDriveNav", ClsidOneDrive, "", available: IsOneDriveInstalled),
            AdvancedFlag("Checkboxes", GroupExplorer, "", "AutoCheckSelect", 1, 0, defaultOn: false,
                notify: TweakNotify.Desktop | TweakNotify.ExplorerWindows),
            AdvancedFlag("CompactView", GroupExplorer, "", "UseCompactMode", 1, 0, defaultOn: false,
                notify: TweakNotify.ExplorerWindows),

            // ---------- Taskleiste ----------
            AdvancedFlag("TaskbarLeft", GroupTaskbar, "", "TaskbarAl", 0, 1, defaultOn: false),
            AdvancedFlag("TaskViewButton", GroupTaskbar, "", "ShowTaskViewButton", 1, 0, defaultOn: true),
            AdvancedFlag("ClockSeconds", GroupTaskbar, "", "ShowSecondsInSystemClock", 1, 0, defaultOn: false),
            new()
            {
                Id = "EndTask",
                Group = GroupTaskbar,
                Glyph = "",
                Default = false,
                Get = () => GetDword(HKCU, Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask") == 1,
                Set = on => SetDword(HKCU, Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", on ? 1 : 0)
            },

            // ---------- Start & Suche ----------
            new()
            {
                Id = "WebSearch",
                Group = GroupStart,
                Glyph = "",
                Default = true,
                NeedsAdmin = true,
                Restart = TweakRestart.Explorer,
                Notify = TweakNotify.Policy,
                NoEffect = () => HasWebSearchProvider() ? null : "NoEffect_Bing",
                Get = () => GetDword(HKCU, ExplorerPolicies, "DisableSearchBoxSuggestions") != 1,
                Set = on =>
                {
                    if (on)
                        DeleteValue(UserHive, ExplorerPolicies, "DisableSearchBoxSuggestions");
                    else
                        SetDword(UserHive, ExplorerPolicies, "DisableSearchBoxSuggestions", 1);
                }
            },
            // Tipps/Empfehlungen und kürzlich hinzugefügte Apps
            StartSectionTweak("StartRecommendations", "",
                () => (GetDword(HKCU, Advanced, "Start_IrisRecommendations") ?? 1) == 1 && (GetDword(HKCU, StartKey, "ShowRecentList") ?? 1) == 1,
                on =>
                {
                    SetDword(HKCU, Advanced, "Start_IrisRecommendations", on ? 1 : 0);
                    SetDword(HKCU, StartKey, "ShowRecentList", on ? 1 : 0);
                }),
            // Aus blendet die Liste nur aus. Start_TrackDocs = 0 würde den ganzen Verlauf löschen; nach dem Einschalten wäre sie leer.
            StartSectionTweak("RecentFiles", "",
                () => (GetDword(HKCU, StartKey, "ShowSuggestedFiles") ?? 1) == 1 && (GetDword(HKCU, Advanced, "Start_TrackDocs") ?? 1) == 1,
                on =>
                {
                    if (on) SetDword(HKCU, Advanced, "Start_TrackDocs", 1);
                    SetDword(HKCU, StartKey, "ShowSuggestedFiles", on ? 1 : 0);
                },
                policy: "NoRecentDocsHistory"),
            new()
            {
                Id = "HibernateMenu",
                Group = GroupStart,
                Glyph = "\uE823",
                Default = false,
                NeedsAdmin = true,
                Available = () => PowerCapabilities().Supported,
                Get = () => GetDword(Registry.LocalMachine, FlyoutMenu, "ShowHibernateOption") == 1 && PowerCapabilities().Enabled,
                Set = on =>
                {
                    // Ohne Ruhezustandsdatei zeigt Windows den Eintrag nicht an.
                    if (on && !PowerCapabilities().Enabled)
                    {
                        using var proc = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/hibernate on")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false
                        });
                        if (proc == null || !proc.WaitForExit(20_000) || proc.ExitCode != 0)
                            throw new InvalidOperationException("Ruhezustand lässt sich nicht aktivieren");
                    }
                    SetDword(Registry.LocalMachine, FlyoutMenu, "ShowHibernateOption", on ? 1 : 0);
                }
            },

            // ---------- System ----------
            new()
            {
                Id = "ClipboardHistory",
                Group = GroupSystem,
                Glyph = "",
                Default = false,
                NoEffect = () => GetDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowClipboardHistory") == 0 ? "NoEffect_Policy" : null,
                Get = () => GetDword(HKCU, @"Software\Microsoft\Clipboard", "EnableClipboardHistory") == 1,
                Set = on => SetDword(HKCU, @"Software\Microsoft\Clipboard", "EnableClipboardHistory", on ? 1 : 0)
            },
            new()
            {
                Id = "PrintScreen",
                Group = GroupSystem,
                Glyph = "",
                Default = true,
                NoEffect = () => IsPackageInstalled("Microsoft.ScreenSketch") ? null : "NoEffect_SnippingTool",
                Get = () => (GetDword(HKCU, @"Control Panel\Keyboard", "PrintScreenKeyForSnippingEnabled") ?? 1) == 1,
                Set = on => SetDword(HKCU, @"Control Panel\Keyboard", "PrintScreenKeyForSnippingEnabled", on ? 1 : 0)
            },
            new()
            {
                Id = "NumLock",
                Group = GroupSystem,
                Glyph = "",
                Default = false,
                Restart = TweakRestart.SignIn,
                Get = () => long.TryParse(GetString(HKCU, @"Control Panel\Keyboard", "InitialKeyboardIndicators"), out long v) && (v & 2) != 0,
                Set = on => SetString(HKCU, @"Control Panel\Keyboard", "InitialKeyboardIndicators", on ? "2" : "0")
            },
            new()
            {
                Id = "MouseAcceleration",
                Group = GroupSystem,
                Glyph = "",
                Default = true,
                Get = () => (GetString(HKCU, @"Control Panel\Mouse", "MouseSpeed") ?? "1") != "0",
                Set = SetMouseAcceleration
            },
            new()
            {
                Id = "GameDvr",
                Group = GroupSystem,
                Glyph = "",
                Default = false,
                NoEffect = () => GetDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR") == 0 ? "NoEffect_Policy"
                    : IsPackageInstalled("Microsoft.XboxGamingOverlay") ? null : "NoEffect_GameBar",
                // "Aufzeichnen, was geschehen ist" in den Windows-Einstellungen
                Get = () => GetDword(HKCU, GameDvrKey, "HistoricalCaptureEnabled") == 1
                            && GetDword(HKCU, GameDvrKey, "AppCaptureEnabled") != 0,
                Set = on =>
                {
                    SetDword(HKCU, GameDvrKey, "HistoricalCaptureEnabled", on ? 1 : 0);
                    if (!on) return;   // eigene Aufnahmen (Win+Alt+R) bleiben möglich
                    SetDword(HKCU, GameDvrKey, "AppCaptureEnabled", 1);
                    SetDword(HKCU, @"System\GameConfigStore", "GameDVR_Enabled", 1);
                }
            },

            // ---------- Datenschutz ----------
            new()
            {
                Id = "AdvertisingId",
                Group = GroupPrivacy,
                Glyph = "",
                Default = true,
                NoEffect = () => GetDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy") == 1 ? "NoEffect_Policy" : null,
                Get = () => (GetDword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled") ?? 1) == 1,
                Set = on => SetDword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", on ? 1 : 0)
            },
            new()
            {
                Id = "WindowsTips",
                Group = GroupPrivacy,
                Glyph = "",
                Default = true,
                Get = () => (GetDword(HKCU, ContentDelivery, "SubscribedContent-338389Enabled") ?? 1) == 1,
                Set = on =>
                {
                    int v = on ? 1 : 0;
                    foreach (string name in new[]
                    {
                        "SubscribedContent-338389Enabled",   // Tipps und Vorschläge
                        "SubscribedContent-338393Enabled",   // Vorschläge in den Einstellungen
                        "SubscribedContent-353694Enabled",
                        "SubscribedContent-353696Enabled",
                        "SoftLandingEnabled",
                        "SystemPaneSuggestionsEnabled"
                    })
                        SetDword(HKCU, ContentDelivery, name, v);
                    SetDword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", v);
                }
            },
        };

        // ------------------------------------------------------------------
        // Explorer öffnen für …
        // ------------------------------------------------------------------

        public static ChoiceTweak ExplorerStart { get; } = new()
        {
            Id = "ExplorerStart",
            Group = GroupExplorer,
            Glyph = "",
            Default = "home",
            Choices = ExplorerStartChoices,
            Get = GetExplorerStart,
            Set = SetExplorerStart
        };

        private static readonly (string Value, Environment.SpecialFolder? Folder)[] KnownFolders =
        {
            ("desktop", Environment.SpecialFolder.DesktopDirectory),
            ("downloads", null),               // nativ über LaunchTo = 3
            ("documents", Environment.SpecialFolder.MyDocuments),
            ("pictures", Environment.SpecialFolder.MyPictures),
            ("music", Environment.SpecialFolder.MyMusic),
            ("videos", Environment.SpecialFolder.MyVideos),
        };
        private static IReadOnlyList<TweakChoice> ExplorerStartChoices()
        {
            var list = new List<TweakChoice>
            {
                new("thispc", Loc.Get("ExplorerStart_ThisPc")),
                new("home", Loc.Get("ExplorerStart_Home")),
            };

            // Handy zuerst, dann OneDrive und andere Cloud-Ordner
            foreach (var root in SyncRoots().OrderBy(r => r.Id.StartsWith("CrossDevice", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
                list.Add(new(SyncPrefix + root.Id, root.Name));

            bool first = true;
            foreach (var (value, _) in KnownFolders)
            {
                list.Add(new(value, Loc.Get("ExplorerStart_" + value), SeparatorBefore: first));
                first = false;
            }

            // Eigener Ordner: der gerade eingestellte, sonst der zuletzt benutzte
            string? custom = GetExplorerStart() is var current && current.StartsWith(CustomPrefix, StringComparison.Ordinal)
                ? current.Substring(CustomPrefix.Length)
                : GetString(HKCU, AppKey, CustomFolderValue);
            if (!string.IsNullOrEmpty(custom))
                list.Add(new(CustomPrefix + custom, FolderLabel(custom), SeparatorBefore: true, ToolTip: custom));
            return list;
        }

        public const string CustomPrefix = "custom:";
        private const string SyncPrefix = "sync:";
        private const string AppKey = @"Software\WindowsCleaner";
        private const string CustomFolderValue = "ExplorerCustomFolder";

        private static string FolderLabel(string path)
        {
            string name = Path.GetFileName(path.TrimEnd('\\'));
            return name.Length > 0 && !name.EndsWith(':') ? name : path;
        }

        private static string GetExplorerStart()
        {
            return (GetDword(HKCU, Advanced, "LaunchTo") ?? 2) switch
            {
                1 => "thispc",
                3 => "downloads",
                4 => SyncRootValue(),
                _ => "home"
            };
        }

        /// <summary>LaunchTo = 4: LaunchToSyncRoot nennt den Ordner; fehlt die Angabe, nimmt Windows den ersten.</summary>
        private static string SyncRootValue()
        {
            string? id = GetString(HKCU, Advanced, "LaunchToSyncRoot");
            if (OwnRootId.Equals(id, StringComparison.OrdinalIgnoreCase)
                && GetString(Registry.LocalMachine, $@"{SyncRootManagerKey}\{OwnRootId}\UserSyncRoots", UserSid) is { Length: > 0 } path)
            {
                foreach (var (value, folder) in KnownFolders)
                    if (folder != null && path.Equals(Environment.GetFolderPath(folder.Value), StringComparison.OrdinalIgnoreCase))
                        return value;
                return CustomPrefix + path;
            }

            var roots = SyncRoots();
            var root = roots.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? roots.FirstOrDefault();
            return root == null ? "home" : SyncPrefix + root.Id;
        }
        private const string SyncRootManagerKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager";

        internal static string UserSid { get; } = CurrentUserSid();
        private static string CurrentUserSid()
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return identity.User!.Value;
        }

        /// <summary>Unser eigener Eintrag neben den Cloud-Ordnern (Aufbau wie von Windows vorgegeben: Anbieter!SID!Konto).</summary>
        private static string OwnRootId => $"WindowsCleaner!{UserSid}!Start";

        private static void SetExplorerStart(string value)
        {
            // Umleitung des "Explorer öffnen"-Befehls (andere Programme) hätte Vorrang vor unserer Auswahl.
            HKCU.DeleteSubKeyTree(ExplorerLaunchKey, throwOnMissingSubKey: false);

            int native = value switch { "thispc" => 1, "home" => 2, "downloads" => 3, _ => 0 };
            if (native != 0)
            {
                SetDword(HKCU, Advanced, "LaunchTo", native);
                RemoveOwnRoot();
                return;
            }

            if (value.StartsWith(SyncPrefix, StringComparison.Ordinal))
            {
                SetString(HKCU, Advanced, "LaunchToSyncRoot", value.Substring(SyncPrefix.Length));
                SetDword(HKCU, Advanced, "LaunchTo", 4);
                RemoveOwnRoot();
                return;
            }

            // Ordner, die Windows nicht direkt anbietet: Windows kann mit jedem angemeldeten Cloud-Ordner
            // starten. Ein eigener Eintrag dort zeigt auf den gewünschten Ordner – das gilt für das
            // Taskleistensymbol und für Win+E. Normale Benutzer dürfen diese Einträge anlegen.
            string path;
            if (value.StartsWith(CustomPrefix, StringComparison.Ordinal))
            {
                path = value.Substring(CustomPrefix.Length);
                SetString(HKCU, AppKey, CustomFolderValue, path);   // bleibt als letzter eigener Ordner in der Liste
            }
            else
            {
                path = Environment.GetFolderPath(KnownFolders.First(k => k.Value == value).Folder!.Value);
            }
            string root = $@"{SyncRootManagerKey}\{OwnRootId}";
            SetString(Registry.LocalMachine, root, "DisplayNameResource", FolderLabel(path));
            SetString(Registry.LocalMachine, root, "IconResource", Environment.SystemDirectory + @"\imageres.dll,-3");
            SetDword(Registry.LocalMachine, root, "Flags", 0);
            SetString(Registry.LocalMachine, root + @"\UserSyncRoots", UserSid, path);
            SetString(HKCU, Advanced, "LaunchToSyncRoot", OwnRootId);
            SetDword(HKCU, Advanced, "LaunchTo", 4);
        }

        private static void RemoveOwnRoot()
        {
            try
            {
                Registry.LocalMachine.DeleteSubKeyTree($@"{SyncRootManagerKey}\{OwnRootId}", throwOnMissingSubKey: false);
            }
            catch (Exception ex)
            {
                App.LogError("Startordner-Eintrag entfernen", ex);   // ohne Wirkung, solange er nicht ausgewählt ist
            }
        }
        private sealed record SyncRoot(string Id, string Name);

        /// <summary>
        /// Angemeldete Cloud-Ordner (OneDrive, per Smartphone-Link verbundenes Handy, …) in der
        /// Reihenfolge, in der Windows sie kennt. Die Id ist genau der Wert für LaunchToSyncRoot.
        /// </summary>
        private static IReadOnlyList<SyncRoot> SyncRoots()
        {
            var roots = new List<SyncRoot>();
            try
            {
                using var manager = Registry.LocalMachine.OpenSubKey(SyncRootManagerKey);
                if (manager == null) return roots;
                foreach (string id in manager.GetSubKeyNames())
                {
                    if (id.Equals(OwnRootId, StringComparison.OrdinalIgnoreCase)) continue;
                    using var users = manager.OpenSubKey(id + @"\UserSyncRoots");
                    if (users?.GetValue(UserSid) is not string { Length: > 0 }) continue;   // gehört einem anderen Benutzer
                    using var entry = manager.OpenSubKey(id);
                    string name = entry?.GetValue("DisplayNameResource") as string ?? "";
                    if (name.StartsWith('@'))
                    {
                        var text = new System.Text.StringBuilder(260);
                        name = SHLoadIndirectString(name, text, text.Capacity, IntPtr.Zero) == 0 ? text.ToString() : "";
                    }
                    roots.Add(new SyncRoot(id, name.Length > 0 ? name : id.Split('!')[0]));
                }
            }
            catch
            {
            }
            return roots;
        }

        public static bool IsOneDriveInstalled() =>
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OneDrive")) ||
            KeyExists(HKCU, $@"Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\{ClsidOneDrive}");

        // ------------------------------------------------------------------
        // Anwenden
        // ------------------------------------------------------------------

        public enum ApplyOutcome { Done, Cancelled, Failed }

        public static ApplyOutcome Apply(ToggleTweak tweak, bool on)
        {
            try
            {
                if (tweak.NeedsAdmin && !CleanerService.IsElevated())
                    return ApplyElevated(tweak.Id, on);

                bool blocked = tweak.IsBlocked?.Invoke(on) == true;
                if (blocked)
                {
                    if (CleanerService.IsElevated())
                        tweak.Unblock!();
                    else if (ApplyElevated(tweak.Id, on) is var unblocked && unblocked != ApplyOutcome.Done)
                        return unblocked;
                }

                tweak.Set(on);
                if (blocked) RestartStartMenu();
                NotifyShell(tweak.Notify);
                return ApplyOutcome.Done;
            }
            catch (Exception ex)
            {
                App.LogError($"Anpassung {tweak.Id}", ex);
                return ApplyOutcome.Failed;
            }
        }

        public static ApplyOutcome Apply(ChoiceTweak tweak, string value)
        {
            try
            {
                tweak.Set(value);
                return ApplyOutcome.Done;
            }
            catch (Exception ex)
            {
                App.LogError($"Anpassung {tweak.Id}", ex);
                return ApplyOutcome.Failed;
            }
        }

        private static ApplyOutcome ApplyElevated(string id, bool on)
        {
            // Einmal bestätigter Helfer (siehe TweakAdminSession), sonst einzelne Windows-Abfrage
            if (TweakAdminSession.TryApply(id, on) is { } applied)
                return applied ? ApplyOutcome.Done : ApplyOutcome.Failed;
            try
            {
                string? exe = Environment.ProcessPath;
                if (exe == null) return ApplyOutcome.Failed;
                var psi = new ProcessStartInfo(exe, $"{ElevatedArgument} {id} {(on ? "1" : "0")} {UserSid}")
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var proc = Process.Start(psi);
                if (proc == null || !proc.WaitForExit(30_000))
                    return ApplyOutcome.Failed;
                return proc.ExitCode == 0 ? ApplyOutcome.Done : ApplyOutcome.Failed;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return ApplyOutcome.Cancelled;
            }
            catch (Exception ex)
            {
                App.LogError($"Anpassung {id} (erhöht)", ex);
                return ApplyOutcome.Failed;
            }
        }

        /// <summary>Erhöhter Hilfsaufruf: --apply-tweak &lt;Id&gt; &lt;0|1&gt; &lt;SID des Nutzers&gt;.</summary>
        public static int RunElevated(string[] args)
        {
            int index = Array.FindIndex(args, a => a.Equals(ElevatedArgument, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index + 2 >= args.Length) return 1;
            return ApplyAsAdmin(args[index + 1], args[index + 2] == "1", index + 3 < args.Length ? args[index + 3] : null) ? 0 : 1;
        }

        /// <summary>Im erhöhten Prozess: nur bekannte Schalter, die wirklich Adminrechte brauchen.</summary>
        internal static bool ApplyAsAdmin(string id, bool on, string? sid)
        {
            var tweak = Toggles.FirstOrDefault(t => t.Id == id && (t.NeedsAdmin || t.Unblock != null));
            if (tweak == null) return false;
            try
            {
                if (sid != null)
                    _elevatedForSid = new System.Security.Principal.SecurityIdentifier(sid).Value;
                if (tweak.Unblock != null)
                    tweak.Unblock();   // nur die Sperre; den Schalter selbst setzt die App ohne Adminrechte
                else
                    tweak.Set(on);
                NotifyShell(tweak.Notify);
                return true;
            }
            catch (Exception ex)
            {
                App.LogError($"Anpassung {tweak.Id} (erhöht)", ex);
                return false;
            }
        }

        /// <summary>Leeres Symbol für den ausgeblendeten Verknüpfungspfeil.</summary>
        private static string BlankIconPath()
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WindowsCleaner", "blank.ico");
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, BlankIcon());
            }
            return path + ",0";
        }

        /// <summary>16×16-Icon, vollständig transparent (32 bpp).</summary>
        private static byte[] BlankIcon()
        {
            const int size = 16;
            int xorBytes = size * size * 4;
            int andBytes = size * 4; // 1 bpp, Zeilen auf 4 Byte aufgefüllt
            int imageBytes = 40 + xorBytes + andBytes;
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            // ICONDIR
            w.Write((short)0); w.Write((short)1); w.Write((short)1);
            // ICONDIRENTRY
            w.Write((byte)size); w.Write((byte)size); w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32); w.Write(imageBytes); w.Write(22);
            // BITMAPINFOHEADER
            w.Write(40); w.Write(size); w.Write(size * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(xorBytes + andBytes); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            w.Write(new byte[xorBytes]);                       // alle Pixel transparent
            w.Write(Enumerable.Repeat((byte)0xFF, andBytes).ToArray()); // Maske: transparent
            return ms.ToArray();
        }

        /// <summary>Ruhezustand: vom PC unterstützt und gerade eingeschaltet (Ruhezustandsdatei vorhanden)?</summary>
        private static (bool Supported, bool Enabled) PowerCapabilities()
        {
            var data = new byte[128];   // SYSTEM_POWER_CAPABILITIES: [6] = SystemS4, [8] = HiberFilePresent
            return GetPwrCapabilities(data) ? (data[6] != 0, data[6] != 0 && data[8] != 0) : (false, false);
        }

        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool GetPwrCapabilities([Out] byte[] capabilities);

        private static void SetMouseAcceleration(bool on)
        {
            SetString(HKCU, @"Control Panel\Mouse", "MouseSpeed", on ? "1" : "0");
            SetString(HKCU, @"Control Panel\Mouse", "MouseThreshold1", on ? "6" : "0");
            SetString(HKCU, @"Control Panel\Mouse", "MouseThreshold2", on ? "10" : "0");

            // Sofort übernehmen (ohne Abmelden).
            int[] values = on ? new[] { 6, 10, 1 } : new[] { 0, 0, 0 };
            SystemParametersInfo(SPI_SETMOUSE, 0, values, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }

        // ------------------------------------------------------------------
        // Explorer benachrichtigen / neu starten
        // ------------------------------------------------------------------

        /// <summary>Windows über eine geänderte Einstellung informieren – nur die Teile, die es betrifft.</summary>
        private static void NotifyShell(TweakNotify notify)
        {
            try
            {
                if (notify.HasFlag(TweakNotify.Desktop))
                    SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
                if (notify.HasFlag(TweakNotify.Taskbar)) Broadcast("TraySettings");
                if (notify.HasFlag(TweakNotify.Policy)) Broadcast("Policy");
                if (notify.HasFlag(TweakNotify.ExplorerWindows)) RefreshExplorerWindows();
            }
            catch
            {
            }
        }

        private static void Broadcast(string area) =>
            SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, area, SMTO_ABORTIFHUNG, 200, out _);

        // ------------------------------------------------------------------
        // Hat ein Schalter auf diesem PC überhaupt eine Wirkung?
        // ------------------------------------------------------------------

        /// <summary>Ist diese Windows-App für den Nutzer installiert? Im Zweifel ja, damit nichts zu Unrecht gesperrt wird.</summary>
        private static bool IsPackageInstalled(string name)
        {
            try
            {
                using var key = HKCU.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
                return key == null || key.GetSubKeyNames().Any(p => p.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return true;
            }
        }

        private static bool _webSearchProvider = true;
        private static long _webSearchCheckedAt = long.MinValue / 2;

        /// <summary>
        /// Seit Windows 11 24H2 liefert eine App die Internetergebnisse im Startmenü (normalerweise Bing). Fehlt sie,
        /// zeigt Windows ohnehin keine. Ältere Versionen haben Bing fest eingebaut.
        /// </summary>
        private static bool HasWebSearchProvider()
        {
            if (Environment.OSVersion.Version.Build < 26100) return true;
            if (Environment.TickCount64 - _webSearchCheckedAt < 3000) return _webSearchProvider;
            try
            {
                _webSearchProvider = IsPackageInstalled("Microsoft.BingSearch")
                    || System.Threading.Tasks.Task.Run(async () => (await Windows.ApplicationModel.AppExtensions.AppExtensionCatalog
                        .Open("com.microsoft.windows.websearchprovider").FindAllAsync()).Count > 0).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                App.LogError("Anbieter der Websuche", ex);
                _webSearchProvider = true;
            }
            _webSearchCheckedAt = Environment.TickCount64;
            return _webSearchProvider;
        }
        /// <summary>Braucht diese Änderung jetzt einen Explorer-Neustart, um überall sichtbar zu sein?</summary>
        public static bool NeedsExplorerRestart(ToggleTweak tweak) =>
            tweak.Restart == TweakRestart.Explorer
            && (!tweak.OnlyForOpenWindows || FindWindow("CabinetWClass", null) != IntPtr.Zero);

        /// <summary>Offene Explorer-Fenster neu laden (wie F5), z. B. für ausgeblendete Dateien.</summary>
        private static void RefreshExplorerWindows()
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type == null) return;
                dynamic shell = Activator.CreateInstance(type)!;
                foreach (dynamic window in shell.Windows())
                {
                    try { window.Refresh(); } catch { }
                }
            }
            catch
            {
            }
        }

        /// <summary>Explorer neu starten (Taskleiste und Desktop sind kurz weg).</summary>
        public static void RestartExplorer()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("explorer"))
                {
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
                    p.Dispose();
                }
            }
            finally
            {
                // Das Suchfenster liest seine Einstellungen (Websuche) nur beim Start; Windows startet es selbst neu.
                foreach (var p in Process.GetProcessesByName("SearchHost"))
                {
                    try { p.Kill(); } catch { }
                    p.Dispose();
                }

                // Startet Windows den Explorer nicht selbst neu, übernehmen wir das.
                System.Threading.Thread.Sleep(1500);
                if (Process.GetProcessesByName("explorer").Length == 0)
                    Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
            }
        }

        private const int SHCNE_ASSOCCHANGED = 0x08000000;
        private const int SHCNF_IDLIST = 0x0000;
        private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int SMTO_ABORTIFHUNG = 0x0002;
        private const int SPI_SETMOUSE = 0x0004;
        private const int SPIF_UPDATEINIFILE = 0x01;
        private const int SPIF_SENDCHANGE = 0x02;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string? windowName);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int SHLoadIndirectString(string source, System.Text.StringBuilder output, int outputLength, IntPtr reserved);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, string lParam,
            int fuFlags, int uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(int uiAction, int uiParam, int[] pvParam, int fWinIni);
    }
}
