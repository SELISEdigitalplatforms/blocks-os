using System.Text.Json.Serialization;

namespace Workflow.DomainService.Nodes.ActionAIAgentV1
{
    public class ActionAIAgentV1Parameters
    {
        public string agent { get; set; } = string.Empty;
        public string AgentId { get; set; } = string.Empty;
        public string WidgetId { get; set; } = string.Empty;
        public string Input { get; set; } = string.Empty;
    }

    /// <summary>Response of the agents service's POST /widget/session (anonymous widget session).</summary>
    public class WidgetSessionResponse
    {
        [JsonPropertyName("sessionId")]
        public string SessionId { get; set; } = default!;

        [JsonPropertyName("conversationId")]
        public string ConversationId { get; set; } = default!;

        [JsonPropertyName("token")]
        public string? Token { get; set; }
    }
}
