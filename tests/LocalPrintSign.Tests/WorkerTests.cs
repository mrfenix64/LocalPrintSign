using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using LocalPrintSign.Core;
using Xunit;

namespace LocalPrintSign.Tests
{
    public sealed class WorkerTests : IDisposable
    {
        private readonly string _tempDir;

        public WorkerTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "lps-worker-" + Guid.NewGuid().ToString("N"));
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
        public void PrintWorker_PrintsOnceDeduplicatesAndTriggersSign()
        {
            var transport = new FakeTransport();
            var printer = new FakePrinter();
            var done = new DoneStore(Path.Combine(_tempDir, "done.json"));
            var logger = new MemoryLogger();
            bool signTriggered = false;

            string data = Convert.ToBase64String(Encoding.ASCII.GetBytes("PRINT 1,1\n"));
            transport.Enqueue("/agent/poll", 200, "{\"sign\":true,\"job\":{\"id\":\"j1\",\"printer\":\"XP\",\"data\":\"" + data + "\"}}");
            transport.Enqueue("/agent/result", 200, "{\"ok\":true}");
            transport.Enqueue("/agent/poll", 200, "{\"sign\":false,\"job\":{\"id\":\"j1\",\"printer\":\"XP\",\"data\":\"" + data + "\"}}");
            transport.Enqueue("/agent/result", 200, "{\"ok\":true}");

            var worker = new PrintWorker(transport, printer, done, logger, new NullStatusSink(), () => signTriggered = true, null, ms => { });
            var cfg = new AgentConfig { Url = "https://example.test", Token = "tok" };

            Assert.True(worker.Run(cfg, true, CancellationToken.None));
            Assert.True(signTriggered);
            Assert.Equal(1, printer.Calls);

            // Повторное задание с тем же id не печатается второй раз.
            Assert.True(worker.Run(cfg, true, CancellationToken.None));
            Assert.Equal(1, printer.Calls);

            string firstResultBody = transport.Sent[1].Body;
            Assert.Contains("\"error\":\"\"", firstResultBody);
            Assert.DoesNotContain("\"reason\"", firstResultBody);
            Assert.DoesNotContain("\"partial\"", firstResultBody);
        }

        [Fact]
        public void PrintWorker_StopsOn401()
        {
            var transport = new FakeTransport();
            transport.Enqueue("/agent/poll", 401, "{\"error\":\"token\"}");
            var worker = new PrintWorker(transport, new FakePrinter(), new DoneStore(Path.Combine(_tempDir, "done.json")), new MemoryLogger(), new NullStatusSink(), null, null, ms => { });

            bool keepRunning = worker.Run(new AgentConfig { Url = "https://example.test", Token = "old" }, true, CancellationToken.None);
            Assert.False(keepRunning);
        }

        [Fact]
        public void SignWorker_SignsPinsAndStopsOn404()
        {
            string thumb = new string('C', 40);
            var configStore = new ConfigStore(Path.Combine(_tempDir, "config.json"));
            var cfg = new AgentConfig { Url = "https://example.test", Token = "tok" };
            configStore.Save(cfg);

            var transport = new FakeTransport();
            var sign = new FakeSignBackend { Thumbprint = thumb };
            string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("hello"));
            transport.Enqueue("/agent/sign/poll", 200, "{\"job\":{\"id\":\"s1\",\"kind\":\"doc_chz\",\"form\":\"detached\",\"inn\":\"123456789012\",\"thumbprint\":\"" + thumb + "\",\"data\":\"" + payload + "\",\"expires_in\":18}}");
            transport.Enqueue("/agent/sign/result", 502, "bad gateway");
            transport.Enqueue("/agent/sign/result", 200, "{\"ok\":true}");

            var worker = new SignWorker(transport, sign, configStore, new MemoryLogger(), new NullStatusSink(), "1.0.0", null, null, ms => { });
            worker.Run(cfg, true, CancellationToken.None);

            Assert.Equal(thumb, configStore.ReadPins()["123456789012"]);
            Assert.Equal(3, transport.Sent.Count);
            Assert.Contains("\"signature\":\"U0lHTg==\"", transport.Sent[2].Body);

            // Отказ по слишком малому сроку не запускает подпись.
            DateTime fixedUtc = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
            var fixedClockWorker = new SignWorker(transport, sign, configStore, new MemoryLogger(), new NullStatusSink(), "1.0.0", () => fixedUtc, null, ms => { });
            transport.Sent.Clear();
            transport.Enqueue("/agent/sign/poll", 200, "{\"job\":{\"id\":\"s2\",\"kind\":\"doc_chz\",\"form\":\"detached\",\"inn\":\"123456789012\",\"thumbprint\":\"" + thumb + "\",\"data\":\"" + payload + "\",\"expires_in\":1.5}}");
            transport.Enqueue("/agent/sign/result", 200, "{\"ok\":true}");
            int callsBefore = sign.SignCalls;
            fixedClockWorker.Run(cfg, true, CancellationToken.None);
            Assert.Equal(callsBefore, sign.SignCalls);
            Assert.Contains("\"reason\":\"too_late\"", transport.Sent[1].Body);

            // 404 чисто завершает опрос.
            transport.Sent.Clear();
            transport.Enqueue("/agent/sign/poll", 404, "{\"error\":\"not_found\"}");
            worker.Run(cfg, false, CancellationToken.None);
            Assert.Single(transport.Sent);
        }

        [Fact]
        public void SignWorker_HandlesProbeAndPinNeeded()
        {
            var configStore = new ConfigStore(Path.Combine(_tempDir, "config.json"));
            var cfg = new AgentConfig { Url = "https://example.test", Token = "tok" };
            configStore.Save(cfg);

            var transport = new FakeTransport();
            var sign = new FakeSignBackend { ForceReason = "pin_needed" };
            transport.Enqueue("/agent/sign/poll", 200, "{\"job\":{\"id\":\"p1\",\"kind\":\"probe\",\"inn\":\"\",\"thumbprint\":\"\",\"expires_in\":120}}");
            transport.Enqueue("/agent/sign/result", 200, "{\"ok\":true}");
            var worker = new SignWorker(transport, sign, configStore, new MemoryLogger(), new NullStatusSink(), "1.0.0", null, null, ms => { });

            worker.Run(cfg, true, CancellationToken.None);
            Assert.Contains("\"probe\"", transport.Sent[1].Body);

            transport.Sent.Clear();
            string thumb = new string('D', 40);
            string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("doc"));
            transport.Enqueue("/agent/sign/poll", 200, "{\"job\":{\"id\":\"s3\",\"kind\":\"doc_chz\",\"form\":\"detached\",\"inn\":\"123456789012\",\"thumbprint\":\"" + thumb + "\",\"data\":\"" + payload + "\",\"expires_in\":15}}");
            transport.Enqueue("/agent/sign/result", 200, "{\"ok\":true}");
            worker.Run(cfg, true, CancellationToken.None);
            Assert.Contains("\"reason\":\"pin_needed\"", transport.Sent[1].Body);
        }

        private sealed class RecordedRequest
        {
            public string Path { get; set; }
            public string Body { get; set; }
        }

        private sealed class FakeTransport : IAgentTransport
        {
            private readonly Dictionary<string, Queue<ApiResponse>> _queues = new Dictionary<string, Queue<ApiResponse>>();
            public List<RecordedRequest> Sent { get; } = new List<RecordedRequest>();
            public bool LastCertificateFailed { get; set; }

            public void Enqueue(string path, int status, string body)
            {
                Queue<ApiResponse> queue;
                if (!_queues.TryGetValue(path, out queue))
                {
                    queue = new Queue<ApiResponse>();
                    _queues[path] = queue;
                }

                queue.Enqueue(new ApiResponse(status, body));
            }

            public ApiResponse PostJson(string baseUrl, string path, string jsonBody, string bearerToken, int timeoutSeconds)
            {
                Sent.Add(new RecordedRequest { Path = path, Body = jsonBody });
                Queue<ApiResponse> queue;
                if (!_queues.TryGetValue(path, out queue) || queue.Count == 0)
                {
                    return new ApiResponse(200, "{}");
                }

                return queue.Dequeue();
            }
        }

        private sealed class FakePrinter : IPrinterBackend
        {
            public int Calls { get; private set; }
            public string[] GetPrinters() { return new[] { "XP" }; }
            public PrintExecutionResult Print(string jobId, string printerName, byte[] tsplData)
            {
                Calls++;
                return new PrintExecutionResult { Ok = true };
            }
        }

        private sealed class FakeSignBackend : ISignBackend
        {
            public string Thumbprint { get; set; } = new string('A', 40);
            public string ForceReason { get; set; }
            public int SignCalls { get; private set; }

            public string GetCspVersion() { return "5.0.13820"; }
            public ProbePayload BuildProbe(DateTime now)
            {
                return new ProbePayload { Csp = "5.0.13820", Certs = new ProbeCertPayload[0] };
            }

            public SignBytesResult SignBytes(
                string inn,
                string thumbprint,
                string form,
                byte[] data,
                IDictionary<string, string> pins,
                DateTime deadlineUtc,
                DateTime nowLocal,
                DateTime nowUtc)
            {
                SignCalls++;
                if (!string.IsNullOrEmpty(ForceReason))
                {
                    return new SignBytesResult { Ok = false, Reason = ForceReason };
                }

                return new SignBytesResult { Ok = true, Signature = "U0lHTg==", Thumbprint = Thumbprint };
            }
        }

        private sealed class MemoryLogger : IAgentLogger
        {
            public List<string> Lines { get; } = new List<string>();
            public void Info(string message) { Lines.Add(message); }
        }
    }
}
