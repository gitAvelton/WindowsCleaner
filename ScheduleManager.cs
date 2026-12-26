using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32.TaskScheduler;

namespace WindowsCleaner
{
    public enum ScheduleResultKind { Success, Error, Info }

    /// <summary>Ergebnis von Einrichten/Entfernen der Planung mit Meldung in der Sprache der Oberfläche.</summary>
    public sealed record ScheduleResult(ScheduleResultKind Kind, string Message)
    {
        public bool IsError => Kind == ScheduleResultKind.Error;
        public bool IsSuccess => Kind == ScheduleResultKind.Success;

        public static ScheduleResult Success(string message) => new(ScheduleResultKind.Success, message);
        public static ScheduleResult Error(string message) => new(ScheduleResultKind.Error, message);
        public static ScheduleResult Info(string message) => new(ScheduleResultKind.Info, message);
    }

    /// <summary>
    /// Verwaltet den Windows-Aufgabenplaner-Task für die automatische Bereinigung.
    /// Nutzt die dahall TaskScheduler Bibliothek (Microsoft.Win32.TaskScheduler).
    /// </summary>
    public static class ScheduleManager
    {
        public const string TaskName = "WindowsCleaner_AutoClean";
        public const string RegisterScheduleArgument = "--register-schedule";
        public const string RemoveScheduleArgument = "--remove-schedule";

        public static bool HasAnyOption(ScheduleSettings s) =>
            s.CleanJunk || s.CleanBrowser || s.CleanExplorer || s.CleanDns || s.CleanUpdates || s.CleanRecycleBin;

        /// <summary>
        /// Erstellt oder aktualisiert den geplanten Task. Verweigert Windows das und läuft die
        /// App nicht erhöht, wird sie einmalig per UAC mit <see cref="RegisterScheduleArgument"/>
        /// neu gestartet. Das gilt auch, wenn die neue Planung selbst keine Adminrechte braucht,
        /// die vorhandene aber mit Adminrechten angelegt wurde.
        /// </summary>
        public static ScheduleResult CreateOrUpdateTask(ScheduleSettings settings)
        {
            if (!HasAnyOption(settings))
            {
                var removed = RemoveTask();
                return removed.IsError ? removed : ScheduleResult.Info(Loc.Get("Schedule_NoAreas"));
            }

            try
            {
                return RegisterTask(settings);
            }
            catch (UnauthorizedAccessException) when (!CleanerService.IsElevated())
            {
                return RegisterElevated(settings);
            }
            catch (Exception ex)
            {
                return Failed("Schedule_SetupError", ex);
            }
        }

        /// <summary>Fehler protokollieren und mit Grund (falls Windows einen nennt) in der nächsten Zeile melden.</summary>
        public static ScheduleResult Failed(string messageKey, Exception ex)
        {
            App.LogError(Loc.Get(messageKey), ex);
            string reason = ex.Message.Trim();
            return ScheduleResult.Error(reason.Length == 0 ? Loc.Get(messageKey) : Loc.Get(messageKey) + Environment.NewLine + reason);
        }

        /// <summary>Registriert den Task direkt (wirft bei fehlenden Rechten).</summary>
        public static ScheduleResult RegisterTask(ScheduleSettings settings)
        {
            var exePath = GetCleanerExePath();
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                return ScheduleResult.Error(Loc.Get("Schedule_ExeNotFound"));

            using var ts = new TaskService();
            TaskDefinition task = ts.GetTask(TaskName)?.Definition ?? ts.NewTask();

            task.RegistrationInfo.Description = Loc.Get("Schedule_TaskDescription");
            task.RegistrationInfo.Author = "Windows Cleaner";
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.StartWhenAvailable = true;
            task.Settings.RunOnlyIfNetworkAvailable = false;
            task.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
            // Eine Bereinigung dauert Sekunden – nach 1 Stunde hängt etwas.
            task.Settings.ExecutionTimeLimit = TimeSpan.FromHours(1);

            task.Triggers.Clear();
            foreach (var trigger in BuildTriggers(settings))
                task.Triggers.Add(trigger);

            task.Actions.Clear();
            task.Actions.Add(new ExecAction(exePath, BuildArguments(settings), Path.GetDirectoryName(exePath) ?? string.Empty));

            // Immer für den angemeldeten Benutzer (auch wenn per UAC erhöht registriert wird).
            using (var identity = WindowsIdentity.GetCurrent())
                task.Principal.UserId = identity.Name;
            task.Principal.LogonType = TaskLogonType.InteractiveToken;
            task.Principal.RunLevel = settings.RunWithHighestPrivileges ? TaskRunLevel.Highest : TaskRunLevel.LUA;

            ts.RootFolder.RegisterTaskDefinition(TaskName, task);

            return SuccessMessage(settings);
        }

        private static ScheduleResult SuccessMessage(ScheduleSettings settings) =>
            ScheduleResult.Success(Loc.Format(settings.RunWithHighestPrivileges ? "Schedule_SetUpAdmin" : "Schedule_SetUp", settings.Describe()));

        /// <summary>
        /// Erzeugt die Auslöser für Intervall, Uhrzeit, Wochentag und Tag im Monat.
        /// Beim monatlichen Intervall mit Tag 29–31 wird in Monaten, die diesen Tag
        /// nicht haben, am letzten Tag des Monats bereinigt.
        /// </summary>
        public static System.Collections.Generic.List<Trigger> BuildTriggers(ScheduleSettings settings)
        {
            DateTime start = DateTime.Today.Add(settings.TimeOfDay);
            var triggers = new System.Collections.Generic.List<Trigger>();

            switch (settings.Interval)
            {
                case "Daily":
                    triggers.Add(new DailyTrigger { DaysInterval = 1, StartBoundary = start });
                    break;

                case "Monthly":
                    int day = Math.Clamp(settings.MonthlyDay, 1, 31);
                    if (day <= 28)
                    {
                        triggers.Add(new MonthlyTrigger { MonthsOfYear = MonthsOfTheYear.AllMonths, DaysOfMonth = new[] { day }, StartBoundary = start });
                        break;
                    }

                    // Monate, die den gewählten Tag haben (Februar zählt nie dazu,
                    // dort greift "letzter Tag" – also der 28. bzw. 29. im Schaltjahr).
                    MonthsOfTheYear withDay = 0, withoutDay = 0;
                    int[] lengths = { 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
                    for (int m = 0; m < 12; m++)
                    {
                        var flag = (MonthsOfTheYear)(1 << m);
                        if (m != 1 && lengths[m] >= day) withDay |= flag;
                        else withoutDay |= flag;
                    }
                    triggers.Add(new MonthlyTrigger { MonthsOfYear = withDay, DaysOfMonth = new[] { day }, StartBoundary = start });
                    triggers.Add(new MonthlyTrigger { MonthsOfYear = withoutDay, DaysOfMonth = Array.Empty<int>(), RunOnLastDayOfMonth = true, StartBoundary = start });
                    break;

                default:
                    triggers.Add(new WeeklyTrigger { WeeksInterval = 1, DaysOfWeek = ToTaskDay(settings.WeeklyDay), StartBoundary = start });
                    break;
            }
            return triggers;
        }

        private static DaysOfTheWeek ToTaskDay(DayOfWeek day) => day switch
        {
            DayOfWeek.Monday => DaysOfTheWeek.Monday,
            DayOfWeek.Tuesday => DaysOfTheWeek.Tuesday,
            DayOfWeek.Wednesday => DaysOfTheWeek.Wednesday,
            DayOfWeek.Thursday => DaysOfTheWeek.Thursday,
            DayOfWeek.Friday => DaysOfTheWeek.Friday,
            DayOfWeek.Saturday => DaysOfTheWeek.Saturday,
            _ => DaysOfTheWeek.Sunday
        };

        /// <summary>
        /// Entfernt die geplante Bereinigung. Wurde der Task mit Adminrechten
        /// angelegt, wird die App dafür einmalig per UAC erhöht gestartet.
        /// </summary>
        public static ScheduleResult RemoveTask()
        {
            try
            {
                using var ts = new TaskService();
                if (ts.GetTask(TaskName) != null)
                    ts.RootFolder.DeleteTask(TaskName, false);
                return ScheduleResult.Success(Loc.Get("Schedule_Removed"));
            }
            catch (UnauthorizedAccessException) when (!CleanerService.IsElevated())
            {
                return RemoveElevated();
            }
            catch (Exception ex)
            {
                return Failed("Schedule_RemoveError", ex);
            }
        }

        private static ScheduleResult RemoveElevated()
        {
            var exePath = GetCleanerExePath();
            if (string.IsNullOrEmpty(exePath))
                return ScheduleResult.Error(Loc.Get("Schedule_ExeNotFound"));

            try
            {
                using var proc = Process.Start(new ProcessStartInfo(exePath, RemoveScheduleArgument)
                {
                    UseShellExecute = true,
                    Verb = "runas"
                });
                if (proc == null || !proc.WaitForExit(60_000) || proc.ExitCode != 0)
                    return ScheduleResult.Error(Loc.Get("Schedule_RemoveFailed"));
                return ScheduleResult.Success(Loc.Get("Schedule_Removed"));
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return ScheduleResult.Error(Loc.Get("Schedule_RemoveCancelled"));
            }
            catch (Exception ex)
            {
                return Failed("Schedule_RemoveError", ex);
            }
        }

        /// <summary>Startet die App einmalig erhöht, damit sie den Task mit Adminrechten anlegt.</summary>
        private static ScheduleResult RegisterElevated(ScheduleSettings settings)
        {
            var exePath = GetCleanerExePath();
            if (string.IsNullOrEmpty(exePath))
                return ScheduleResult.Error(Loc.Get("Schedule_ExeNotFound"));

            try
            {
                ScheduleStore.Save(settings);
                using var proc = Process.Start(new ProcessStartInfo(exePath, RegisterScheduleArgument)
                {
                    UseShellExecute = true,
                    Verb = "runas"
                });
                if (proc == null || !proc.WaitForExit(60_000))
                    return ScheduleResult.Error(Loc.Get("Schedule_AdminFailed"));

                return proc.ExitCode == 0
                    ? SuccessMessage(settings)
                    : ScheduleResult.Error(Loc.Get("Schedule_AdminFailed"));
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return ScheduleResult.Error(Loc.Get("Schedule_AdminCancelled"));
            }
            catch (Exception ex)
            {
                return Failed("Schedule_SetupError", ex);
            }
        }

        /// <summary>Existenz, Aktiviert-Status und nächster Termin des Tasks.</summary>
        public static (bool Exists, bool Enabled, DateTime? NextRun) GetTaskInfo()
        {
            try
            {
                using var ts = new TaskService();
                var task = ts.GetTask(TaskName);
                if (task == null) return (false, false, null);
                DateTime next = task.NextRunTime;
                return (true, task.Enabled, next > DateTime.MinValue ? next : null);
            }
            catch { return (false, false, null); }
        }

        /// <summary>Prüft, ob der Task existiert (egal ob aktiviert).</summary>
        public static bool TaskExists()
        {
            try
            {
                using var ts = new TaskService();
                return ts.GetTask(TaskName) != null;
            }
            catch { return false; }
        }

        /// <summary>Prüft, ob der Task existiert und aktiviert ist.</summary>
        public static bool IsTaskActive()
        {
            try
            {
                using var ts = new TaskService();
                var task = ts.GetTask(TaskName);
                return task != null && task.Enabled;
            }
            catch { return false; }
        }

        private static string GetCleanerExePath()
        {
            // Der laufende Prozess ist die zuverlässigste Quelle.
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath) &&
                Path.GetFileName(processPath).Equals("WindowsCleaner.exe", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(processPath))
                return processPath;

            var exe = Path.Combine(AppContext.BaseDirectory, "WindowsCleaner.exe");
            if (File.Exists(exe)) return exe;

            // Fallback: Standard-Installationsordner des Setups ({autopf} ohne Adminrechte).
            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var installed = Path.Combine(localApp, "Programs", "WindowsCleaner", "WindowsCleaner.exe");
            if (File.Exists(installed)) return installed;

            return string.Empty;
        }

        private static string BuildArguments(ScheduleSettings settings)
        {
            var parts = new System.Collections.Generic.List<string> { AutoCleanRunner.AutoCleanArgument };
            if (settings.CleanJunk) parts.Add("--junk");
            if (settings.CleanBrowser) parts.Add("--browser");
            if (settings.CleanExplorer) parts.Add("--explorer");
            if (settings.CleanDns) parts.Add("--dns");
            if (settings.CleanUpdates) parts.Add("--updates");
            if (settings.CleanRecycleBin) parts.Add("--recyclebin");
            return string.Join(" ", parts);
        }
    }
}
