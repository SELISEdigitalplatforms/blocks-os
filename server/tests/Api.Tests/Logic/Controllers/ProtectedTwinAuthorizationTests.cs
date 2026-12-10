using System.Reflection;
using Blocks.Genesis;
using Api.Controllers.Logic;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;

namespace Api.Tests.Logic.Controllers
{
    /// <summary>
    /// Actions that have a protected twin in os/release carry the same named permission (owner decision 2026-10-14).
    /// Mail/GetMailBoxMails was anonymous; it now needs sign-in through its [ProtectedEndPoint].
    /// No plain [Authorize] next to a [ProtectedEndPoint] (owner decision 2026-10-14): the ProtectedEndPoint is itself
    /// an AuthorizeAttribute and its handler already rejects anonymous callers.
    /// Actions with no reusable twin get blocks-logic::<area>::read|manage (owner decision 2026-10-14).
    /// </summary>
    public class ProtectedTwinAuthorizationTests
    {
        private const string R = "blocks-release::";

        public static IEnumerable<object[]> Protected() => new[]
        {
            Row(typeof(CertificateController), "UploadCertificate", "blocks-os::project::mutate-token-validation-params"),
            Row(typeof(NotificationController), "Gets", "blocks-os::notification::gets"),
            Row(typeof(NotificationController), "Get", "blocks-os::notification::gets"),
            // Push runtime for admins: same permissions as the os notification configuration endpoints.
            Row(typeof(global::Api.Controllers.Logic.NotifierPushStatusController), "GetPushStatus", "blocks-os::notification::gets"),
            Row(typeof(global::Api.Controllers.Logic.NotifierPushTestController), "SendPushTest", "blocks-os::notification::save"),
            Row(typeof(global::Api.Controllers.Logic.NotifierPushTestController), "SendNotificationPushTest", "blocks-os::notification::save"),
            Row(typeof(global::Api.Controllers.Logic.NotifierDeviceAdminController), "GetAllDevices", "blocks-os::notification::gets"),
            Row(typeof(global::Api.Controllers.Logic.NotifierDeviceAdminController), "RemoveAnyDevice", "blocks-os::notification::save"),
            Row(typeof(global::Api.Controllers.Logic.ProjectController), "Gets", "blocks-os::project::projects"),
            Row(typeof(global::Api.Controllers.Logic.ProjectController), "Get", "blocks-os::project::projects"),
            Row(typeof(global::Api.Controllers.Logic.PeopleController), "Gets", "blocks-os::people::gets"),
            Row(typeof(global::Api.Controllers.Logic.ServiceController), "GetAll", "blocks-os::service::gets"),
            Row(typeof(MailController), "Gets", "blocks-os::mail::gets"),
            Row(typeof(SecretController), "GetAll", "blocks-os::secret::gets"),
            Row(typeof(DeploymentController), "IsAuthorized", R + "auth::authorization-status"),
            Row(typeof(DeploymentController), "AccessToken", R + "auth::access-token"),
            Row(typeof(DeploymentController), "RemoveAuthorization", R + "auth::remove-authorization"),
            Row(typeof(DeploymentController), "DeleteAuthorization", R + "auth::delete-authorization"),
            Row(typeof(DeploymentController), "GetReposList", R + "build::repos-list"),
            Row(typeof(DeploymentController), "GetUser", R + "github::user"),
            Row(typeof(DeploymentController), "GetRepos", R + "github::repos"),
            Row(typeof(DeploymentController), "GetBranches", R + "github::branches"),
            Row(typeof(DeploymentController), "GithubBranchExists", R + "github::branch-exists"),
            Row(typeof(DeploymentController), "UpdateRepoDomain", R + "build::repo-domain-update"),
        };

        private static object[] Row(Type t, string action, string resource) => new object[] { t, action, resource };

        [Theory]
        [MemberData(nameof(Protected))]
        public void ActionHasItsNamedPermission(Type controller, string action, string expected)
        {
            var method = controller.GetMethod(action, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
            method.GetCustomAttribute<ProtectedEndPointAttribute>()!.ResourceName.Should().Be(expected);
            method.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
            HasPlainAuthorize(method).Should().BeFalse("[ProtectedEndPoint] already requires sign-in");
        }

        [Fact]
        public void MailBoxMailsNowRequiresSignIn()
        {
            // Sign-in comes from the ProtectedEndPoint (itself an AuthorizeAttribute); no plain [Authorize] beside it.
            var method = typeof(MailController).GetMethod(nameof(MailController.GetMailBoxMails))!;
            method.GetCustomAttribute<ProtectedEndPointAttribute>()!.ResourceName.Should().Be("blocks-logic::mail::read");
            method.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
            HasPlainAuthorize(method).Should().BeFalse();
        }

        private static bool HasPlainAuthorize(MethodInfo method) =>
            method.GetCustomAttributes<AuthorizeAttribute>().Any(a => a.GetType() == typeof(AuthorizeAttribute));

        // New blocks-logic permissions (owner decision 2026-10-14): actions with only [Authorize] and no reusable twin.
        // GET / read-only = ::read, create / update / delete / send / run = ::manage. No plain [Authorize] beside it.
        private const string L = "blocks-logic::";

        public static IEnumerable<object[]> NewLogicPermissions() => new[]
        {
            Row(typeof(StorageController), "GetPreSignedUrlForUpload", L + "storage-file::manage"),
            Row(typeof(StorageController), "CompleteUpload", L + "storage-file::manage"),
            Row(typeof(StorageController), "GetFile", L + "storage-file::read"),
            Row(typeof(StorageController), "GetFiles", L + "storage-file::read"),
            Row(typeof(StorageController), "DeleteFile", L + "storage-file::manage"),
            Row(typeof(MailController), "SendToAny", L + "mail::send-any"),
            Row(typeof(MailController), "Send", L + "mail::manage"),
            Row(typeof(MailController), "GetMailBoxMails", L + "mail::read"),
            Row(typeof(MailController), "GetMailBoxMail", L + "mail::read"),
            Row(typeof(MonitorController), "GetMonitorList", L + "monitor::read"),
            Row(typeof(MonitorController), "GetMonitorListByRepoId", L + "monitor::read"),
            Row(typeof(MonitorController), "GetMonitorById", L + "monitor::read"),
            Row(typeof(MonitorController), "GetIncidentList", L + "monitor::read"),
            Row(typeof(MonitorController), "GetMonitorDetails", L + "monitor::read"),
            Row(typeof(MonitorController), "GetMonitorResponseTime", L + "monitor::read"),
            Row(typeof(MonitorController), "GetMonitorDownTime", L + "monitor::read"),
            Row(typeof(MonitorController), "IsExternalServiceConfigured", L + "monitor::read"),
            Row(typeof(HealthController), "SaveHealth", L + "health::manage"),
            Row(typeof(HealthController), "UpdateHealth", L + "health::manage"),
            Row(typeof(HealthController), "DeleteHealth", L + "health::manage"),
            Row(typeof(LanguageController), "Gets", L + "language::read"),
            Row(typeof(global::Api.Controllers.Logic.TemplateController), "Gets", L + "template::read"),
            Row(typeof(global::Api.Controllers.Logic.NotifierController), "GetUnreadNotificationsBySubscriptionFilter", L + "notifier::read"),
            Row(typeof(global::Api.Controllers.Logic.NotifierController), "MarkAllNotificationAsRead", L + "notifier::manage"),
            Row(typeof(global::Api.Controllers.Logic.NotifierController), "MarkNotificationAsRead", L + "notifier::manage"),
            Row(typeof(global::Api.Controllers.Logic.NotifierController), "GetNotifications", L + "notifier::read"),
            Row(typeof(global::Api.Controllers.Logic.NotifierDevicesController), "RegisterDevice", L + "notifier::manage"),
            Row(typeof(global::Api.Controllers.Logic.NotifierDevicesController), "RemoveDevice", L + "notifier::manage"),
            Row(typeof(global::Api.Controllers.Logic.NotifierPushWebConfigController), "GetPushWebConfig", L + "notifier::manage"),
            Row(typeof(SchedulerController), "CreateSchedule", L + "scheduler::manage"),
            Row(typeof(SchedulerController), "UpdateSchedule", L + "scheduler::manage"),
            Row(typeof(SchedulerController), "DeleteSchedule", L + "scheduler::manage"),
            Row(typeof(SchedulerController), "GetSchedules", L + "scheduler::read"),
            Row(typeof(SchedulerController), "PreviewScheduleRuns", L + "scheduler::read"),
            Row(typeof(ScheduleExecutionsController), "GetScheduleExecutions", L + "scheduler::read"),
            Row(typeof(ScheduleExecutionsController), "GetScheduleExecution", L + "scheduler::read"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "GetAll", L + "workflow::read"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "Get", L + "workflow::read"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "Create", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "Duplicate", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "Update", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "Import", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "Delete", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "CreateVersion", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "UpdateVersion", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "GetVersions", L + "workflow::read"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "GetWorkflowByVersion", L + "workflow::read"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "PublishNewVersion", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "PublishVersion", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "Unpublish", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "Restore", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "StepExecute", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "TriggerListener", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "ManualRun", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "GetExecutions", L + "workflow::read"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "GetExecution", L + "workflow::read"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "ResumeExecution", L + "workflow::manage"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "GetExecutionLogs", L + "workflow::read"),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "LastSuccessfullExecution", L + "workflow::read"),
            // Actions the editors pick (blocks-os owns the list): workflow read for the node, function read for the Trigger section.
            Row(typeof(global::Api.Controllers.Logic.ActionsController), "GetForWorkflow", L + "workflow::read"),
            Row(typeof(global::Api.Controllers.Logic.ActionsController), "GetForFunction", L + "function::read"),
        };

        [Theory]
        [MemberData(nameof(NewLogicPermissions))]
        public void ActionHasItsNewLogicPermission(Type controller, string action, string expected)
        {
            var method = controller.GetMethod(action, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
            method.GetCustomAttribute<ProtectedEndPointAttribute>()!.ResourceName.Should().Be(expected);
            method.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
            // Owner decision 2026-10-14: no plain [Authorize] next to the ProtectedEndPoint (itself an AuthorizeAttribute).
            HasPlainAuthorize(method).Should().BeFalse();
        }

        /// <summary>The Functions editor endpoints (2026-12): reads need function::read, every change function::manage.</summary>
        private const string FunctionRead = "blocks-logic::function::read";
        private const string FunctionManage = "blocks-logic::function::manage";

        public static IEnumerable<object[]> FunctionEditorPermissions() => new[]
        {
            Row(typeof(FunctionAppChangesController), "Changes", FunctionManage),
            Row(typeof(FunctionAppDraftController), "Update", FunctionManage),
            Row(typeof(FunctionAppDraftController), "Conflict", FunctionRead),
            Row(typeof(FunctionAppWorkspaceController), "Discard", FunctionManage),
            Row(typeof(FunctionAppWorkspaceController), "DiffSummary", FunctionRead),
            Row(typeof(FunctionAppCommitsController), "RestoreVersion", FunctionManage),
            Row(typeof(FunctionAppConfigController), "Set", FunctionManage),
            Row(typeof(FunctionAppConfigController), "Remove", FunctionManage),
            Row(typeof(FunctionAppLockfileController), "Get", FunctionRead),
            Row(typeof(FunctionAppLockfileController), "Set", FunctionManage),
            Row(typeof(FunctionAppConfigController), "Status", FunctionRead),
            Row(typeof(FunctionAppDeployController), "GetPlan", FunctionRead),
            Row(typeof(FunctionAppDeployController), "SetPlan", FunctionManage),
            Row(typeof(FunctionAppDeployController), "RecordLive", FunctionManage),
            Row(typeof(FunctionAppAuditController), "Audit", FunctionRead),
            // Project export (read) and import into the draft (manage, also for listing other projects as sources).
            Row(typeof(FunctionAppExportController), "Summary", FunctionRead),
            Row(typeof(FunctionAppExportController), "Export", FunctionRead),
            Row(typeof(FunctionAppImportController), "Zip", FunctionManage),
            Row(typeof(FunctionAppImportController), "Project", FunctionManage),
            Row(typeof(FunctionAppImportReviewController), "GetFile", FunctionManage),
            Row(typeof(FunctionAppImportReviewController), "Apply", FunctionManage),
            Row(typeof(FunctionAppImportSourcesController), "Projects", FunctionManage),
            Row(typeof(FunctionAppImportSourcesController), "Versions", FunctionManage),
        };

        [Theory]
        [MemberData(nameof(FunctionEditorPermissions))]
        public void FunctionEditorActionHasItsPermission(Type controller, string action, string expected)
            => ActionHasItsNewLogicPermission(controller, action, expected);

        [Fact]
        public void NewLogicPermissionListIsComplete()
        {
            NewLogicPermissions().Should().HaveCount(61, "the Blocks Event Trigger catalog endpoints (5) were replaced by the two Actions reads, 2026-11-04, and Workflow/ManualRun was added (#164)");
            NewLogicPermissions().Select(r => (string)r[2]).Distinct().Should().HaveCount(16, "Actions/GetForFunction uses the seeded function::read, 2026-11-04");
        }

        [Theory]
        [InlineData(typeof(global::Api.Controllers.Logic.FunctionAppCallerController), "RolePermissions")]
        public void CallerRoutes_NeedASignedInCaller_ButNoNamedPermission(Type controller, string action)
        {
            // Asked by function code with its caller's token: the callers of a function are the project's users.
            var method = controller.GetMethod(action, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
            method.GetCustomAttribute<ProtectedEndPointAttribute>().Should().BeNull();
            method.GetCustomAttributes<AuthorizeAttribute>().Should().ContainSingle();
            method.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>().Should().BeNull();
        }

        // Open by design (data plane with its own check, or a public callback): no named permission, no [Authorize].
        public static IEnumerable<object[]> OpenByDesign() => new[]
        {
            Row(typeof(HealthController), "Ping", ""),
            Row(typeof(global::Api.Controllers.Logic.NotifierSendController), "Notify", ""),
            Row(typeof(global::Api.Controllers.Logic.NotifierSendController), "SendSecretNotification", ""),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "Webhook", ""),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "TestWebhook", ""),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "WebhookByHeader", ""),
            Row(typeof(global::Api.Controllers.Logic.WorkflowController), "TestWebhookByHeader", ""),
            Row(typeof(global::Api.Controllers.Logic.SesEventsController), "Receive", ""),
            Row(typeof(global::Api.Controllers.Logic.ProxiesController), "Gateway", ""),
        };

        [Theory]
        [MemberData(nameof(OpenByDesign))]
        public void OpenByDesignRoutesStayOpen(Type controller, string action, string _)
        {
            var method = controller.GetMethod(action, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
            method.Should().NotBeNull();
            method.GetCustomAttribute<ProtectedEndPointAttribute>().Should().BeNull();
            method.GetCustomAttributes<AuthorizeAttribute>().Should().BeEmpty();
        }
    }
}
