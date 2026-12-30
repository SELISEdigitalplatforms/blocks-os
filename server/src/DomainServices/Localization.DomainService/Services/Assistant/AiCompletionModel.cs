using Newtonsoft.Json;
using System.Net;

namespace Localization.DomainService.Services
{
    public class AiCompletionModel
    {
        /// <summary>The Azure OpenAI deployment's model.</summary>
        public const string ModelName = "gpt-4o-mini";

        /// <summary>The placeholder sentence; the batch prompt repeats it word for word.</summary>
        public const string PlaceholderSentence =
            "Keep every placeholder in double curly braces, like {{count}} or {{name}}, exactly as written: never translate, rename, reorder its name, or remove it.";

        /// <summary>The single-item system prompt.</summary>
        public const string SystemPrompt =
            "You are a translator for UI text. Output EXACTLY the translated UI text and NOTHING ELSE. No quotes, no explanation, no metadata, no JSON wrappers, no punctuation beyond what belongs to the translated text itself. If the original text is blank, return an empty string. Preserve casing and punctuation only as appropriate for the UI element. Do not include surrounding whitespace or newlines. " + PlaceholderSentence;

        public string model { get; set; }
        public List<Message> messages { get; set; }
        public double temperature { get; set; }

        /// <summary>Structured outputs (<c>{ type: "json_schema", json_schema: {...} }</c>); left out of the payload when null.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public object? response_format { get; set; }

        /// <summary>The single-item messages: <see cref="SystemPrompt"/>, then <paramref name="content"/> as the user message.</summary>
        public static IReadOnlyList<ModelMessage> SingleItemMessages(string content) => new[]
        {
            new ModelMessage(ModelMessage.SystemRole, SystemPrompt),
            new ModelMessage(ModelMessage.UserRole, content)
        };

        public AiCompletionModel ConstructCommand(string content, double temperature)
        {
            return new AiCompletionModel
            {
                model = ModelName,
                messages = new List<Message>
                {
                    new Message { role = "system", content = SystemPrompt },
                    new Message { role = "user", content = content }
                },
                temperature = temperature
            };
        }
    }

    public class Message
    {
        public string role { get; set; }
        public string content { get; set; }
    }

    public class RestResponse
    {
        public HttpStatusCode HttpStatusCode { set; get; }
        public dynamic ResponseData { get; set; }

        /// <summary>How long the server asked the caller to wait (429 Retry-After); null when it did not say.</summary>
        public TimeSpan? RetryAfter { get; set; }
    }
}
