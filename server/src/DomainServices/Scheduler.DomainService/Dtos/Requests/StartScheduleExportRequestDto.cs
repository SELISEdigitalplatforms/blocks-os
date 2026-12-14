namespace Scheduler.DomainService.Dtos.Requests
{
    /// <summary><c>Scheduler/StartScheduleExport</c>: exactly one of <c>{ "all": true }</c> or <c>{ "itemIds": [...] }</c>.</summary>
    public sealed class StartScheduleExportRequestDto
    {
        public bool? All { get; set; }

        public IReadOnlyList<string>? ItemIds { get; set; }
    }
}
