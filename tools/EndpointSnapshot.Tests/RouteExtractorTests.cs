using EndpointSnapshot;
using FluentAssertions;
using Xunit;

namespace EndpointSnapshot.Tests;

public class RouteExtractorTests
{
    private static List<SnapshotEndpoint> Extract(string source) =>
        RouteExtractor.Extract(source, "os", "server/Api/Controllers/X.cs").ToList();

    private static void Has(IEnumerable<SnapshotEndpoint> all, string method, string template, bool anonymous) =>
        all.Should().Contain(e => e.Method == method && e.Template == template && e.Anonymous == anonymous,
            "{0} {1} (anonymous={2}) should be extracted", method, template, anonymous);

    [Fact]
    public void Controller_and_action_tokens_are_resolved_and_api_is_prefixed()
    {
        var all = Extract("""
            [Route("[controller]/[action]")]
            public class ProjectController : ControllerBase
            {
                [HttpPost] public IActionResult Save() => null;
                [HttpGet] public Task<IActionResult> GetAsync() => null;
            }
            """);

        all.Should().HaveCount(2);
        Has(all, "POST", "api/Project/Save", true);
        Has(all, "GET", "api/Project/Get", true);
        all.Select(e => e.Area).Should().OnlyContain(a => a == "os");
        all[0].Source.Should().Be("server/Api/Controllers/X.cs (ProjectController)");
    }

    [Fact]
    public void Absolute_action_route_is_not_prefixed_again()
    {
        var all = Extract("""
            [Route("[controller]/[action]")]
            public class FunctionsController : ControllerBase
            {
                [HttpGet("~/api/fn/{functionId}/{**path}")] public IActionResult Run() => null;
            }
            """);

        all.Should().ContainSingle();
        Has(all, "GET", "api/fn/{functionId}/{**path}", true);
    }

    [Fact]
    public void Host_without_genesis_convention_keeps_templates_unprefixed()
    {
        var all = RouteExtractor.Extract("""
            [Route("[controller]/[action]")]
            public class SesEventsController : ControllerBase
            {
                [HttpPost] public IActionResult Receive() => null;
            }
            """, "logic", "SesEventsController.cs", routePrefix: null).ToList();

        all.Should().ContainSingle();
        Has(all, "POST", "SesEvents/Receive", true);
    }

    [Fact]
    public void Absolute_route_on_a_host_without_prefix_is_kept()
    {
        var all = RouteExtractor.Extract("""
            [Route("SesEvents")]
            public class SesEventsController : ControllerBase
            {
                [HttpPost("~/SesEvents/Receive")] public IActionResult Receive() => null;
            }
            """, "logic", "", routePrefix: null).ToList();

        Has(all, "POST", "SesEvents/Receive", true);
    }

    [Fact]
    public void Class_route_that_already_starts_with_api_is_not_double_prefixed()
    {
        var all = Extract("""
            [Route("api/Things")]
            public class ThingsController : ControllerBase
            {
                [HttpGet("list")] public IActionResult List() => null;
            }
            """);

        Has(all, "GET", "api/Things/list", true);
    }

    [Fact]
    public void Allow_anonymous_on_action_or_class_sets_anonymous()
    {
        var all = Extract("""
            [Route("[controller]/[action]")]
            public class AController : ControllerBase
            {
                [HttpGet] [AllowAnonymous] public IActionResult Open() => null;
                [HttpGet] [ProtectedEndPoint("x::y")] public IActionResult Closed() => null;
            }
            [Route("[controller]/[action]")]
            [Authorize]
            public class BController : ControllerBase
            {
                [HttpGet] public IActionResult Secure() => null;
                [HttpGet] [AllowAnonymous] public IActionResult Public() => null;
            }
            [Route("[controller]/[action]")]
            [AllowAnonymous]
            public class CController : ControllerBase
            {
                [HttpGet] [Authorize] public IActionResult Still() => null;
            }
            """);

        Has(all, "GET", "api/A/Open", true);
        Has(all, "GET", "api/A/Closed", false);
        Has(all, "GET", "api/B/Secure", false);
        Has(all, "GET", "api/B/Public", true);
        Has(all, "GET", "api/C/Still", true);
    }

    [Fact]
    public void Action_without_any_authorization_attribute_is_public()
    {
        var all = Extract("""
            [Route("[controller]/[action]")]
            public class OpenController : ControllerBase
            {
                [HttpGet] public IActionResult Ping() => null;
            }
            """);

        Has(all, "GET", "api/Open/Ping", true);
    }

    [Fact]
    public void Optional_token_attribute_does_not_make_an_action_protected()
    {
        var all = Extract("""
            [Route("Notifier/[action]")]
            public class NotifierSendController : ControllerBase
            {
                [HttpPost] [NotifierOptionalToken] public IActionResult Notify() => null;
            }
            """);

        Has(all, "POST", "api/Notifier/Notify", true);
    }

    [Fact]
    public void Two_http_attributes_on_one_method_yield_two_endpoints()
    {
        var all = Extract("""
            [Route("files")]
            public class FileController : ControllerBase
            {
                [HttpGet("GetFile")]
                [HttpGet("get-file")]
                public IActionResult GetFile() => null;

                [HttpGet("x")]
                [HttpPost("x")]
                public IActionResult Both() => null;
            }
            """);

        all.Should().HaveCount(4);
        Has(all, "GET", "api/files/GetFile", true);
        Has(all, "GET", "api/files/get-file", true);
        Has(all, "GET", "api/files/x", true);
        Has(all, "POST", "api/files/x", true);
    }

    [Fact]
    public void Accept_verbs_yields_one_endpoint_per_verb_with_its_absolute_route()
    {
        var all = Extract("""
            [Route("[controller]/[action]")]
            public class FunctionsController : ControllerBase
            {
                [AllowAnonymous]
                [AcceptVerbs("GET", "POST", Route = "~/api/fn/{functionId}/{**path}")]
                public IActionResult Invoke() => null;
            }
            """);

        all.Should().HaveCount(2);
        Has(all, "GET", "api/fn/{functionId}/{**path}", true);
        Has(all, "POST", "api/fn/{functionId}/{**path}", true);
    }

    [Fact]
    public void Constants_and_constraints_are_kept_verbatim()
    {
        var all = Extract("""
            [Route("gateway")]
            public class DataGatewayController : ControllerBase
            {
                private const string Collection = "{entity:" + SchemaNameRouteConstraint.Name + "}";
                private const string Record = Collection + "/{itemId}";

                [HttpGet(Collection)] public IActionResult List() => null;
                [HttpPatch(Record)] public IActionResult Patch() => null;
            }
            public sealed class SchemaNameRouteConstraint
            {
                public const string Name = "schemaName";
            }
            """);

        Has(all, "GET", "api/gateway/{entity:schemaName}", true);
        Has(all, "PATCH", "api/gateway/{entity:schemaName}/{itemId}", true);
    }

    [Fact]
    public void Action_name_attribute_replaces_the_action_token_and_async_suffix_is_stripped()
    {
        var all = Extract("""
            [Route("[controller]/[action]")]
            public class WorkflowController : ControllerBase
            {
                [HttpPost] [ActionName("webhook-test")] public IActionResult Whatever() => null;
                [HttpPost] public Task<IActionResult> RunAsync() => null;
            }
            """);

        Has(all, "POST", "api/Workflow/webhook-test", true);
        Has(all, "POST", "api/Workflow/Run", true);
    }

    [Fact]
    public void Non_action_static_and_private_methods_are_ignored()
    {
        var all = Extract("""
            [Route("[controller]/[action]")]
            public class HelperController : ControllerBase
            {
                [HttpGet] public IActionResult Real() => null;
                [NonAction] [HttpGet] public IActionResult Skipped() => null;
                public static int Parse() => 1;
                private IActionResult Hidden() => null;
            }
            """);

        all.Should().ContainSingle();
    }

    [Fact]
    public void Commented_out_attributes_are_ignored()
    {
        var all = Extract("""
            [Route("[controller]/[action]")]
            public class CommentedController : ControllerBase
            {
                //[Authorize]
                [HttpGet] public IActionResult Open() => null;
            }
            """);

        Has(all, "GET", "api/Commented/Open", true);
    }

    [Fact]
    public void Class_that_is_not_a_controller_is_ignored()
    {
        var all = Extract("""
            public class Plain
            {
                [HttpGet] public int Foo() => 1;
            }
            """);

        all.Should().BeEmpty();
    }

    [Fact]
    public void Controller_without_class_route_uses_action_templates_as_given()
    {
        var all = Extract("""
            public class LooseController : ControllerBase
            {
                [HttpGet("loose/thing")] public IActionResult Thing() => null;
            }
            """);

        Has(all, "GET", "loose/thing", true);
    }
}
