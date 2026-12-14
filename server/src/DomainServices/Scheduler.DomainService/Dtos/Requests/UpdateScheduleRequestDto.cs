using Scheduler.DomainService.Models;

namespace Scheduler.DomainService.Dtos.Requests
{
    public class UpdateScheduleRequestDto : CreateScheduleRequestDto
    {
        public string ItemId { get; set; }
        /// <summary>Omitted = false, as before Create gained its own default of true.</summary>
        public new bool IsActive { get; set; }
    }
}
