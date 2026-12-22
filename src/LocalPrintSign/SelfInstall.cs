using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocalPrintSign
{
    internal static class AutoRunManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "LocalPrintSign";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    return key != null && key.GetValue(ValueName) is string;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetEnabled(bool enabled, string exePath)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null)
                {
                    return;
                }

                if (enabled)
                {
                    key.SetValue(ValueName, "\"" + exePath + "\" --minimized");
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                }
            }
        }
    }

    internal static class SelfInstall
    {
        public static string DefaultInstallDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LocalPrintSign");
            }
        }

        public static string DefaultExePath
        {
            get { return Path.Combine(DefaultInstallDir, "LocalPrintSign.exe"); }
        }

        public static bool IsRunningFromInstallDir()
        {
            string current = Path.GetFullPath(Application.ExecutablePath);
            string target = Path.GetFullPath(DefaultExePath);
            return string.Equals(current, target, StringComparison.OrdinalIgnoreCase);
        }

        public static void StopOtherInstancesInInstallDir()
        {
            int selfId = Process.GetCurrentProcess().Id;
            string target = Path.GetFullPath(DefaultExePath);
            foreach (Process proc in Process.GetProcessesByName("LocalPrintSign"))
            {
                try
                {
                    if (proc.Id == selfId)
                    {
                        continue;
                    }

                    string file = Path.GetFullPath(proc.MainModule.FileName);
                    if (string.Equals(file, target, StringComparison.OrdinalIgnoreCase))
                    {
                        proc.Kill();
                        proc.WaitForExit(3000);
                    }
                }
                catch
                {
                    // Нет доступа или процесс уже завершился.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }

        public static string CopyToInstallDir()
        {
            Directory.CreateDirectory(DefaultInstallDir);
            string source = Path.GetFullPath(Application.ExecutablePath);
            string target = Path.GetFullPath(DefaultExePath);
            if (!string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(source, target, true);
            }

            return target;
        }

        public static void WaitForMutexRelease(string mutexName, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                Mutex existing;
                try
                {
                    if (!Mutex.TryOpenExisting(mutexName, out existing))
                    {
                        return;
                    }
                }
                catch
                {
                    return;
                }

                using (existing)
                {
                    int remaining = (int)Math.Max(50, (deadline - DateTime.UtcNow).TotalMilliseconds);
                    try
                    {
                        if (existing.WaitOne(Math.Min(250, remaining)))
                        {
                            existing.ReleaseMutex();
                            return;
                        }
                    }
                    catch (AbandonedMutexException)
                    {
                        try
                        {
                            existing.ReleaseMutex();
                        }
                        catch
                        {
                            // Мьютекс уже отпущен.
                        }

                        return;
                    }
                }
            }
        }

        public static void ScheduleSelfDeleteAndRemoveData(string dataDir)
        {
            string defaultExe = Path.GetFullPath(DefaultExePath);
            string defaultDir = Path.GetFullPath(DefaultInstallDir);
            try
            {
                AutoRunManager.SetEnabled(false, defaultExe);
            }
            catch
            {
                // Продолжаем очистку файлов.
            }

            string[] files = new[]
            {
                "config.json", "config.json.tmp",
                "done.json", "done.json.tmp",
                "agent.log", "agent.log.1",
                "sign.log", "sign.log.1"
            };
            foreach (string name in files)
            {
                try
                {
                    string path = Path.Combine(dataDir, name);
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
                catch
                {
                    // Игнорируем занятые файлы.
                }
            }

            // Удаляем только каталог установки %LOCALAPPDATA%\LocalPrintSign, никогда не трогая Downloads или чужие папки.
            if (IsRunningFromInstallDir())
            {
                string cmd = string.Format(
                    "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{0}\" & rmdir \"{1}\"",
                    defaultExe,
                    defaultDir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = cmd,
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                return;
            }

            try
            {
                if (File.Exists(defaultExe))
                {
                    File.Delete(defaultExe);
                }

                if (Directory.Exists(defaultDir))
                {
                    Directory.Delete(defaultDir, false);
                }
            }
            catch
            {
                // Если файл занят другим процессом или папка не пуста, оставляем остальное на ручную очистку.
            }
        }
    }
}
