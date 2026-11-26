namespace Worker.Routing.Wire;

/// <summary>
/// Logic's <c>Scheduler.DomainService.Models.PublishScheduleCommand</c> (<c>SchedulerTriggerConsumer</c>) and
/// localization's <c>Localization.DomainService.Services.UilmStorage.PublishScheduleCommand</c>
/// (<c>UilmMaintenanceConsumer</c>) share this name; the router takes the body as received (see <see cref="WireMessages"/>).
/// </summary>
public sealed class PublishScheduleCommand : RawMessage;
