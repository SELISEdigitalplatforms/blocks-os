using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Newtonsoft.Json;

namespace Localization.DomainService.Tests.Services.Assistant
{
    /// <summary>One request the fake model client received.</summary>
    internal sealed record ModelCall(IReadOnlyList<ModelMessage> Messages, double Temperature, ModelJsonSchema? Schema, CancellationToken Token)
    {
        public bool IsBatch => Schema != null;
        public string System => Messages[0].Content;
        public string User => Messages[^1].Content;
        public bool IsCorrection => User.Contains(TranslationBatchPromptBuilder.CorrectionItemHeading, StringComparison.Ordinal);

        /// <summary>The fenced source texts of a batch prompt, in item order.</summary>
        public List<string> Sources => BatchTranslationFakes.FencedBlocks(User);

        /// <summary>The fenced source text of a single-item prompt (its last fenced block).</summary>
        public string SingleSource => BatchTranslationFakes.FencedBlocks(User)[^1];
    }

    /// <summary>
    /// A deterministic <see cref="ITranslationModelClient"/>: batch calls answer every item ("T " + source) in strict
    /// JSON, single calls answer "S " + source, unless a step or handler says otherwise. Counts calls in flight.
    /// </summary>
    internal sealed class FakeModelClient : ITranslationModelClient
    {
        private readonly object _lock = new();
        private readonly Queue<Func<ModelCall, Task<ModelCompletion>>> _batchSteps = new();
        private int _inFlight;
        private int _maxInFlight;

        public List<ModelCall> Calls { get; } = new();
        public Func<string, string> BatchTranslate { get; set; } = source => "T " + source;
        public Func<string, string> CorrectionTranslate { get; set; } = source => "C " + source;
        public Func<ModelCall, Task<ModelCompletion>>? SingleHandler { get; set; }
        public Func<ModelCall, Task<ModelCompletion>>? BatchHandler { get; set; }
        /// <summary>Real-time pause per call, so calls overlap (concurrency tests).</summary>
        public TimeSpan Pause { get; set; }

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);
        public List<ModelCall> BatchCalls { get { lock (_lock) return Calls.Where(c => c.IsBatch).ToList(); } }
        public List<ModelCall> SingleCalls { get { lock (_lock) return Calls.Where(c => !c.IsBatch).ToList(); } }

        public FakeModelClient ThenBatch(Func<ModelCall, Task<ModelCompletion>> step)
        {
            lock (_lock) _batchSteps.Enqueue(step);
            return this;
        }

        public FakeModelClient ThenBatch(ModelCompletion completion) => ThenBatch(_ => Task.FromResult(completion));

        public async Task<ModelCompletion> CompleteAsync(IReadOnlyList<ModelMessage> messages, double temperature, ModelJsonSchema? jsonSchema,
            CancellationToken cancellationToken)
        {
            var call = new ModelCall(messages, temperature, jsonSchema, cancellationToken);
            Func<ModelCall, Task<ModelCompletion>>? step = null;
            lock (_lock)
            {
                Calls.Add(call);
                if (call.IsBatch && _batchSteps.Count > 0) step = _batchSteps.Dequeue();
            }

            var now = Interlocked.Increment(ref _inFlight);
            int seen;
            while ((seen = Volatile.Read(ref _maxInFlight)) < now && Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen) { }
            try
            {
                if (Pause > TimeSpan.Zero) await Task.Delay(Pause, CancellationToken.None);
                if (step != null) return await step(call);
                if (call.IsBatch) return BatchHandler != null ? await BatchHandler(call) : EchoBatch(call);
                return SingleHandler != null ? await SingleHandler(call) : Text("S " + call.SingleSource);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        public ModelCompletion EchoBatch(ModelCall call)
        {
            var translate = call.IsCorrection ? CorrectionTranslate : BatchTranslate;
            return Text(BatchTranslationFakes.Answer(call.Sources.Select((source, index) => (index + 1, (object?)translate(source)))));
        }

        public static ModelCompletion Text(string text, string finishReason = "stop") =>
            new() { Text = text, FinishReason = finishReason, StatusCode = System.Net.HttpStatusCode.OK };
    }

    /// <summary>An <see cref="AssistantService"/> over a fake model client whose delays advance the manual clock.</summary>
    internal sealed class BatchTestService : AssistantService
    {
        private readonly ManualTimeProvider _clock;
        public List<TimeSpan> Delays { get; } = new();

        public BatchTestService(ILogger<AssistantService> logger, IConfiguration configuration, IGlossaryRepository repository,
            IGlossaryMatcherCache? cache, ManualTimeProvider clock, IAssistantConcurrencyGate? gate, ITranslationModelClient client)
            : base(logger, configuration, new HttpClient(), new Mock<ILocalizationSecret>().Object, repository, cache, clock, gate)
        {
            _clock = clock;
            ModelClient = client;
        }

        protected override Task Delay(TimeSpan delay, CancellationToken cancellationToken)
        {
            lock (Delays) Delays.Add(delay);
            _clock.Advance(delay);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    /// <summary>Collects every formatted log message and exception text.</summary>
    internal sealed class ListLogger<T> : ILogger<T>
    {
        private readonly List<(LogLevel Level, string Message)> _entries = new();

        public List<(LogLevel Level, string Message)> Entries { get { lock (_entries) return _entries.ToList(); } }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception) + (exception == null ? "" : " | " + exception);
            lock (_entries) _entries.Add((logLevel, text));
        }
    }

    internal static class BatchTranslationFakes
    {
        public const string Tenant = "batch-347-tenant";
        public const string Second = "l2";
        public const string Third = "l3";

        public static IConfiguration Config(bool enforcement = true, params (string Key, string? Value)[] values)
        {
            var settings = new Dictionary<string, string?>
            {
                [GlossaryEnforcement.EnabledKey] = enforcement ? "true" : "false",
                ["ChatGptTemperature"] = "0.1"
            };
            foreach (var (key, value) in values) settings[key] = value;
            return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        }

        public static IGlossaryMatcherCache Cache(params BlocksGlossary[] glossaries) =>
            new GlossaryMatcherCache(_ => Task.FromResult(glossaries.ToList()));

        public static SuggestLanguageRequest Query(string source, string language = Second, string? module = "m1", string? context = null,
            List<string>? glossaryIds = null, string? moduleDescription = null) => new()
            {
                SourceText = source,
                CurrentLanguage = "Default language",
                CurrentLanguageCode = "l1",
                DestinationLanguage = language == Second ? "Second language" : "Third language",
                DestinationLanguageCode = language,
                ModuleId = module,
                ElementApplicationContext = moduleDescription,
                ElementDetailContext = context,
                GlossaryIds = glossaryIds,
                Temperature = 0.1
            };

        public static BlocksGlossary NewGlossary(string id, string name, GlossaryRule rule, string? value = null, bool global = true,
            List<string>? modules = null, string? definition = null, List<string>? forbidden = null) => new()
            {
                ItemId = id,
                Name = name,
                IsGlobal = global,
                ModuleIds = modules,
                SchemaVersion = 2,
                Status = GlossaryStatus.Approved,
                Rule = rule,
                Context = definition!,
                Translations = value == null && forbidden == null
                    ? new List<GlossaryTranslation>()
                    : new List<GlossaryTranslation> { new() { Language = Second, Value = value ?? "", ForbiddenValues = forbidden ?? new List<string>() } }
            };

        /// <summary><c>{"items":[{"i":…,"text":…}]}</c> from (index, text) pairs; a text may be any JSON value.</summary>
        public static string Answer(IEnumerable<(int Index, object? Text)> items) =>
            JsonConvert.SerializeObject(new { items = items.Select(i => new { i = i.Index, text = i.Text }) });

        /// <summary>Every block between two identical fence lines (three or more backticks), in order.</summary>
        public static List<string> FencedBlocks(string text)
        {
            var blocks = new List<string>();
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (!IsFence(lines[i])) continue;
                var end = Array.FindIndex(lines, i + 1, l => l == lines[i]);
                if (end < 0) break;
                blocks.Add(string.Join("\n", lines[(i + 1)..end]));
                i = end;
            }
            return blocks;
        }

        private static bool IsFence(string line) => line.Length >= 3 && line.All(c => c == '`');
    }
}
