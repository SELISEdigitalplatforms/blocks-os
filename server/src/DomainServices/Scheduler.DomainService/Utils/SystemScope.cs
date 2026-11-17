using Blocks.Genesis;

namespace Scheduler.DomainService.Utils
{
    /// <summary>
    /// Runs a read with no user in <see cref="BlocksContext"/>, so the data-access layer takes its system path (no
    /// user policy), then puts the caller's context back.
    /// </summary>
    internal static class SystemScope
    {
        public static async Task<T> RunAsync<T>(Func<Task<T>> read)
        {
            ArgumentNullException.ThrowIfNull(read);
            var previous = BlocksContext.GetContext();
            BlocksContext.ClearContext();
            try
            {
                return await read().ConfigureAwait(false);
            }
            finally
            {
                if (previous is null)
                {
                    BlocksContext.ClearContext();
                }
                else
                {
                    BlocksContext.SetContext(previous, true);
                }
            }
        }
    }
}
