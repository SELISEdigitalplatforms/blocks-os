namespace Monitor.DomainService.Health
{
    /// <summary>
    /// Last-ping time of every inbound-ping monitor, shared by every process that receives or checks pings.
    /// The in-memory default serves a single process; <see cref="RedisHeartbeatStore"/> serves several replicas.
    /// </summary>
    public interface IHeartbeatStore
    {
        Task RecordPingAsync(string itemId, DateTimeOffset at);

        Task<DateTimeOffset?> GetLastPingAsync(string itemId);
    }
}
