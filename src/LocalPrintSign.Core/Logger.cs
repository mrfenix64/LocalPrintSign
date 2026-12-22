using System;
using System.IO;
using System.Text;

namespace LocalPrintSign.Core
{
    public interface IAgentLogger
    {
        void Info(string message);
    }

    public sealed class FileLogger : IAgentLogger
    {
        public const long DefaultLimitBytes = 1024 * 1024;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly object _sync = new object();

        public FileLogger(string path, long limitBytes = DefaultLimitBytes)
        {
            Path = path;
            LimitBytes = limitBytes;
        }

        public string Path { get; }
        public long LimitBytes { get; }

        public void Info(string message)
        {
            if (string.IsNullOrEmpty(Path))
            {
                return;
            }

            lock (_sync)
            {
                try
                {
                    string dir = System.IO.Path.GetDirectoryName(Path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    if (File.Exists(Path) && new FileInfo(Path).Length > LimitBytes)
                    {
                        string backup = Path + ".1";
                        if (File.Exists(backup))
                        {
                            File.Delete(backup);
                        }

                        File.Move(Path, backup);
                    }

                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + (message ?? string.Empty) + Environment.NewLine;
                    File.AppendAllText(Path, line, Utf8NoBom);
                }
                catch
                {
                    // Ошибки записи журнала не должны останавливать печать и подпись.
                }
            }
        }
    }
}
