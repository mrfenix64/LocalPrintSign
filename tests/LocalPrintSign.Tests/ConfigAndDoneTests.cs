using System;
using System.IO;
using LocalPrintSign.Core;
using Xunit;

namespace LocalPrintSign.Tests
{
    public sealed class ConfigAndDoneTests : IDisposable
    {
        private readonly string _tempDir;

        public ConfigAndDoneTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "lps-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        [Fact]
        public void ConfigStore_SavesSimpleJsonAndPinsOnlyFirstThumbprint()
        {
            string path = Path.Combine(_tempDir, "config.json");
            var store = new ConfigStore(path);
            store.Save(new AgentConfig { Url = "https://example.test/", Token = "tok-1" });

            string thumb1 = new string('A', 40);
            string thumb2 = new string('B', 40);

            Assert.True(store.AddPin("123456789012", thumb1.ToLowerInvariant()));
            Assert.False(store.AddPin("123456789012", thumb2));

            string rawJson = File.ReadAllText(path);
            Assert.Contains("\"pins\":{\"123456789012\":\"" + thumb1 + "\"}", rawJson);
            Assert.DoesNotContain(thumb2, rawJson);

            AgentConfig loaded = store.Load();
            Assert.Equal("https://example.test", loaded.Url);
            Assert.Equal("tok-1", loaded.Token);
            Assert.Equal(thumb1, loaded.Pins["123456789012"]);

            // Повторная привязка перезаписывает конфиг без pins.
            store.Save(new AgentConfig { Url = "https://example.test", Token = "tok-2" });
            Assert.Empty(store.ReadPins());
        }

        [Fact]
        public void ConfigStore_ReadPinsReturnsNullForCorruptedFile()
        {
            string path = Path.Combine(_tempDir, "config.json");
            File.WriteAllText(path, "{broken-json");
            var store = new ConfigStore(path);

            Assert.Null(store.Load());
            Assert.Null(store.ReadPins());
        }

        [Fact]
        public void DoneStore_KeepsLast200Ids()
        {
            string path = Path.Combine(_tempDir, "done.json");
            var done = new DoneStore(path);

            for (int i = 1; i <= 205; i++)
            {
                done.Add("job_" + i);
            }

            var all = done.ReadAll();
            Assert.Equal(200, all.Count);
            Assert.False(done.Contains("job_1"));
            Assert.False(done.Contains("job_5"));
            Assert.True(done.Contains("job_6"));
            Assert.True(done.Contains("job_205"));
        }
    }
}
