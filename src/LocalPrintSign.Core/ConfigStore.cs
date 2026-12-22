using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Text;

namespace LocalPrintSign.Core
{
    [DataContract]
    public sealed class AgentConfig
    {
        [DataMember(Name = "url")]
        public string Url { get; set; }

        [DataMember(Name = "token")]
        public string Token { get; set; }

        [DataMember(Name = "pins", EmitDefaultValue = false)]
        public Dictionary<string, string> Pins { get; set; }
    }

    public sealed class ConfigStore
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly object _sync = new object();

        public ConfigStore(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Путь к config.json пуст.", nameof(path));
            }

            Path = path;
        }

        public string Path { get; }

        public AgentConfig Load()
        {
            lock (_sync)
            {
                if (!File.Exists(Path))
                {
                    return null;
                }

                try
                {
                    string json = File.ReadAllText(Path, Utf8NoBom);
                    var cfg = JsonCodec.Deserialize<AgentConfig>(json);
                    if (cfg == null)
                    {
                        return null;
                    }

                    if (cfg.Pins == null)
                    {
                        cfg.Pins = new Dictionary<string, string>(StringComparer.Ordinal);
                    }

                    return cfg;
                }
                catch
                {
                    return null;
                }
            }
        }

        public void Save(AgentConfig config)
        {
            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            lock (_sync)
            {
                var toSave = new AgentConfig
                {
                    Url = (config.Url ?? string.Empty).TrimEnd('/'),
                    Token = config.Token ?? string.Empty,
                    Pins = config.Pins != null && config.Pins.Count > 0
                        ? new Dictionary<string, string>(config.Pins, StringComparer.Ordinal)
                        : null
                };
                WriteAtomic(Path, JsonCodec.Serialize(toSave));
            }
        }

        public Dictionary<string, string> ReadPins()
        {
            var cfg = Load();
            if (cfg == null)
            {
                return null;
            }

            var copy = new Dictionary<string, string>(StringComparer.Ordinal);
            if (cfg.Pins != null)
            {
                foreach (var pair in cfg.Pins)
                {
                    if (!string.IsNullOrEmpty(pair.Key) && !string.IsNullOrEmpty(pair.Value))
                    {
                        copy[pair.Key] = pair.Value.Trim().ToUpperInvariant();
                    }
                }
            }

            return copy;
        }

        // Первая успешная подпись для ИНН закрепляет отпечаток; повторный вызов существующий отпечаток не меняет.
        public bool AddPin(string inn, string thumbprint)
        {
            if (string.IsNullOrWhiteSpace(inn) || string.IsNullOrWhiteSpace(thumbprint))
            {
                return false;
            }

            string normalized = thumbprint.Replace(" ", string.Empty).ToUpperInvariant();
            if (!CspRules.IsThumbprint(normalized))
            {
                return false;
            }

            lock (_sync)
            {
                if (!File.Exists(Path))
                {
                    return false;
                }

                AgentConfig cfg;
                try
                {
                    cfg = JsonCodec.Deserialize<AgentConfig>(File.ReadAllText(Path, Utf8NoBom));
                }
                catch
                {
                    return false;
                }

                if (cfg == null)
                {
                    return false;
                }

                var pins = new Dictionary<string, string>(StringComparer.Ordinal);
                if (cfg.Pins != null)
                {
                    foreach (var pair in cfg.Pins)
                    {
                        pins[pair.Key] = (pair.Value ?? string.Empty).ToUpperInvariant();
                    }
                }

                if (pins.ContainsKey(inn))
                {
                    return false;
                }

                pins[inn] = normalized;
                cfg.Pins = pins;
                WriteAtomic(Path, JsonCodec.Serialize(cfg));
                return true;
            }
        }

        internal static void WriteAtomic(string path, string content)
        {
            string dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = path + ".tmp";
            File.WriteAllText(tmp, content, Utf8NoBom);
            if (File.Exists(path))
            {
                File.Replace(tmp, path, null);
            }
            else
            {
                File.Move(tmp, path);
            }
        }
    }

    public sealed class DoneStore
    {
        public const int DefaultLimit = 200;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly object _sync = new object();

        public DoneStore(string path, int limit = DefaultLimit)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Путь к done.json пуст.", nameof(path));
            }

            if (limit < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }

            Path = path;
            Limit = limit;
        }

        public string Path { get; }
        public int Limit { get; }

        public bool Contains(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }

            lock (_sync)
            {
                var ids = ReadInternal();
                return ids.Contains(id);
            }
        }

        public IList<string> ReadAll()
        {
            lock (_sync)
            {
                return ReadInternal();
            }
        }

        public void Add(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return;
            }

            lock (_sync)
            {
                var ids = ReadInternal();
                ids.Add(id);
                if (ids.Count > Limit)
                {
                    ids.RemoveRange(0, ids.Count - Limit);
                }

                ConfigStore.WriteAtomic(Path, JsonCodec.Serialize(ids.ToArray()));
            }
        }

        private List<string> ReadInternal()
        {
            if (!File.Exists(Path))
            {
                return new List<string>();
            }

            try
            {
                string json = File.ReadAllText(Path, Utf8NoBom);
                var items = JsonCodec.Deserialize<string[]>(json);
                return items == null ? new List<string>() : new List<string>(items);
            }
            catch
            {
                return new List<string>();
            }
        }
    }
}
