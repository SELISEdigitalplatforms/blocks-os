using System.Text;
using System.Text.RegularExpressions;
using Blocks.Genesis;
using Microsoft.Extensions.Logging;
using Workflow.DomainService.Actions;

namespace Functions.DomainService.TenantApp.Actions
{
    /// <summary>The function side of the Action trigger: puts a received action in the tenant inbox.</summary>
    public interface IFunctionActionTriggerService
    {
        /// <summary>Never throws: what cannot be routed is logged (Genesis would drop the message anyway).</summary>
        Task StartAsync(BlocksAction action);
    }

    /// <summary>
    /// The Action trigger for functions: a <see cref="BlocksAction"/> from Genesis (<c>blocks_logic_action_function_listener</c>)
    /// goes to the tenant inbox <c>fn:{t}:in</c> (<see cref="IFunctionAppActionRouter"/>).
    /// <list type="bullet">
    /// <item><b>The tenant is the message's context</b> (Genesis rebuilds <see cref="BlocksContext"/> from the message),
    /// never a payload field.</item>
    /// <item><b>Checked first:</b> event id length, action name shape and data size.</item>
    /// <item><b>Switch re-checked:</b> the tenant's <c>actions</c> list is read again; an action that is missing or whose
    /// Function switch is off is dropped (it may have been turned off after Genesis sent it).</item>
    /// <item><b>Redelivery is safe:</b> each inbox item carries an idempotency key per event and function.</item>
    /// </list>
    /// </summary>
    public sealed class FunctionAppActionTrigger : IFunctionActionTriggerService
    {
        /// <summary>The most a received action's data may hold, in UTF-8 bytes.</summary>
        public const int MaxPayloadBytes = 64 * 1024;

        private const int MaxEventIdChars = 256;

        /// <summary>The shape of an action name a function may subscribe to (for example <c>iam.user.created</c>).</summary>
        private static readonly Regex NamePattern = new(
            @"^[a-z][a-z0-9_.-]{2,63}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

        private readonly IFunctionAppActionRouter _router;
        private readonly IActionsRepository _actions;
        private readonly ILogger<FunctionAppActionTrigger> _logger;

        public FunctionAppActionTrigger(IFunctionAppActionRouter router, IActionsRepository actions, ILogger<FunctionAppActionTrigger> logger)
        {
            _router = router;
            _actions = actions;
            _logger = logger;
        }

        public async Task StartAsync(BlocksAction action)
        {
            try
            {
                await HandleAsync(action);
            }
            catch (Exception ex)
            {
                // Genesis swallows a consumer's exception and the message is gone: say so in the log.
                _logger.LogError(ex, "Action {EventId} could not be put in the function app inbox", action?.Id);
            }
        }

        private async Task HandleAsync(BlocksAction? action)
        {
            var tenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty;
            if (action is null)
            {
                _logger.LogWarning("An empty action was received");
                return;
            }

            if (string.IsNullOrWhiteSpace(tenantId))
            {
                _logger.LogWarning("Action {EventId} has no tenant in its context; dropped", action.Id);
                return;
            }

            var problem = Check(action);
            if (problem is not null)
            {
                _logger.LogWarning("Action {EventId} in tenant {TenantId} is invalid: {Problem}", action.Id, tenantId, problem);
                return;
            }

            // The switch may have been turned off after Genesis sent it.
            var definition = await _actions.FindAsync(action.Action);
            if (definition is not { Function: true })
            {
                _logger.LogInformation("Action {Action} ({EventId}) is not on for functions in tenant {TenantId}; dropped",
                    action.Action, action.Id, tenantId);
                return;
            }

            await _router.RouteAsync(tenantId, action);
        }

        /// <summary>Why the action cannot be used; null when it can. Never contains payload text.</summary>
        internal static string? Check(BlocksAction action)
        {
            if (string.IsNullOrWhiteSpace(action.Id) || action.Id.Length > MaxEventIdChars) return "the event id is missing or too long";
            if (!IsValidName(action.Action)) return "the action name is not valid";
            if (Encoding.UTF8.GetByteCount(action.DataJson ?? string.Empty) > MaxPayloadBytes) return "the data is over the size limit";
            return null;
        }

        private static bool IsValidName(string? name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            try
            {
                return NamePattern.IsMatch(name);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
