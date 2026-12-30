using System.Net;
using System.Reflection;
using Api.Composition;
using Blocks.Genesis;
using Api.Composition.Localization;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Entities;
using Blocks.Hosting.Configuration;
using FluentAssertions;
using Localization.DomainService.Services;
using Localization.DomainService.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Localization;

/// <summary>What the localization area keeps from its old host (design §7.4) on the merged Api.</summary>
[Collection(ApiCollection.Name)]
public sealed class LocalizationAreaTests(ApiFactory api)
{
    private const string AreaPath = "/api/localization/Language/Gets";

    [Fact]
    public async Task Json_responses_of_the_area_are_compressed_with_brotli()
    {
        using var client = api.CreateTenantClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, AreaPath);
        request.Headers.Add("Accept-Encoding", "br");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.Should().ContainSingle().Which.Should().Be("br");
    }

    [Fact]
    public async Task Json_responses_of_the_area_are_compressed_with_gzip_when_brotli_is_not_accepted()
    {
        using var client = api.CreateTenantClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, AreaPath);
        request.Headers.Add("Accept-Encoding", "gzip");

        using var response = await client.SendAsync(request);

        response.Content.Headers.ContentEncoding.Should().ContainSingle().Which.Should().Be("gzip");
    }

    [Fact]
    public async Task Responses_of_other_areas_are_not_compressed()
    {
        using var client = api.CreateTenantClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/os/Version");
        request.Headers.Add("Accept-Encoding", "br, gzip");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.Should().BeEmpty("compression runs on /api/localization only");
    }

    [Theory]
    [InlineData("/api/localization/Key/GetUilmFile?Guid=none&Language=en-US&ModuleName=none")]
    [InlineData("/api/localization/Key/GetUilmManifest")]
    [InlineData("/api/localization/Module/Gets")]
    [InlineData("/api/localization/Language/Gets")]
    public async Task Public_endpoints_stay_anonymous(string path)
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized).And.NotBe(HttpStatusCode.Forbidden)
            .And.NotBe(HttpStatusCode.NotFound, "the route exists");
    }

    [Fact]
    public async Task Protected_endpoints_still_need_a_token()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync("/api/localization/Config/GetWebHookForCurrentTenant");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("GET", "/api/Module/Gets", "/api/localization/Module/Gets")]
    [InlineData("GET", "/api/Language/Gets", "/api/localization/Language/Gets")]
    [InlineData("POST", "/api/Key/Gets", "/api/localization/Key/Gets")]
    public async Task The_old_os_consoles_urls_reach_localization_with_only_the_host_cookie(string method, string legacy, string area)
    {
        using var client = api.CreateTenantClient();

        using var viaArea = await Send(client, method, area);
        using var viaLegacy = await Send(client, method, legacy);

        viaArea.StatusCode.Should().NotBe(HttpStatusCode.NotFound, "the area route exists");
        // Equal statuses alone would also pass if both were refused: the host cookie must authenticate the call.
        viaArea.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized, "the host cookie is promoted to a bearer token");
        viaLegacy.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized, "the host cookie is promoted to a bearer token");
        viaLegacy.StatusCode.Should().Be(viaArea.StatusCode, "the legacy path is served by the localization area, not os");
        (await viaLegacy.Content.ReadAsStringAsync()).Should().Be(await viaArea.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        // Only the host cookie (IAM's access cookie named after the host), as the merged console sends it.
        request.Headers.Add("Cookie", $"{ApiFactory.TenantHost}={ApiFactory.TestToken()}");
        if (method == "POST")
        {
            request.Content = new StringContent("{\"pageNumber\":1,\"pageSize\":1}", System.Text.Encoding.UTF8, "application/json");
        }

        return client.SendAsync(request);
    }

    [Fact]
    public void The_form_limit_is_the_old_hosts_15_MB()
    {
        LocalizationArea.FormLimitBytes.Should().Be(15L * 1024 * 1024);
    }

    [Fact]
    public void The_azure_openai_cap_is_the_distributed_one_with_the_same_name_and_size()
    {
        var gate = api.Services.GetRequiredService<IAssistantConcurrencyGate>();

        gate.Should().BeOfType<DistributedAssistantConcurrencyGate>();
        DistributedAssistantConcurrencyGate.Name.Should().Be("localization:azure-openai");
        DistributedAssistantConcurrencyGate.Capacity.Should().Be(8);
    }

    [Fact]
    public void The_secret_is_the_one_loaded_at_startup_not_a_lazy_vault_load()
    {
        var descriptor = api.ServiceDescriptors.Single(d => d.ServiceType == typeof(ILocalizationSecret));

        descriptor.ImplementationInstance.Should().NotBeNull("passed in explicitly, so no vault read happens at first use");
    }

    [Fact]
    public void Services_that_read_configuration_get_localizations_area_view()
    {
        var root = api.Services.GetRequiredService<IConfiguration>();
        foreach (var service in new object[]
                 {
                     api.Services.GetRequiredService<IAssistantService>(),
                     api.Services.GetRequiredService<INotificationService>(),
                     api.Services.GetRequiredService<ITranslationModelResolver>(),
                 })
        {
            var field = service.GetType().GetField("_configuration", BindingFlags.Instance | BindingFlags.NonPublic);
            field.Should().NotBeNull(service.GetType().Name);
            field!.GetValue(service).Should().NotBeSameAs(root, $"{service.GetType().Name} reads through areas.For(\"localization\")");
        }
    }

    [Fact]
    public void The_assistant_gets_the_registered_Blocks_Agents_model_resolver()
    {
        var assistant = api.Services.GetRequiredService<IAssistantService>();

        var field = assistant.GetType().GetField("_modelResolver", BindingFlags.Instance | BindingFlags.NonPublic);
        field!.GetValue(assistant).Should().BeSameAs(api.Services.GetRequiredService<ITranslationModelResolver>());
    }

    [Fact]
    public void The_api_declares_localizations_queues_next_to_os()
    {
        const string rabbitConnection = "amqp://guest:guest@localhost:5672";
        var rabbit = ApiMessaging.Configuration(rabbitConnection);
        var subscriptions = rabbit.RabbitMqConfiguration!.ConsumerSubscriptions.ToList();
        var names = subscriptions.Select(s => s.QueueName).ToList();

        names.Should().Contain([Constants.UilmQueue, Constants.UilmImportExportQueue, Constants.TranslateAllKeysQueue,
            Constants.TranslateBlocksLanguageKeyQueue, Constants.TranslateBlocksLanguageKeysQueue, Constants.UilmMaintenanceQueue,
            Constants.EnvironmentDataMigrationQueue]);

        var os = Identifier.DomainService.Shared.IdentifierConstants.GetMessageConfiguration(rabbitConnection)
            .RabbitMqConfiguration!.ConsumerSubscriptions.ToList();
        names.Should().Contain(os.Select(s => s.QueueName), "every queue os declares is still declared");
        names.Should().OnlyHaveUniqueItems("a queue is declared once");

        // os is unchanged: its subscription of the shared topic queue is the one kept, not localization's declare-only one.
        foreach (var expected in os)
        {
            var kept = subscriptions.Single(s => s.QueueName == expected.QueueName);
            foreach (var property in typeof(ConsumerSubscription).GetProperties())
            {
                property.GetValue(kept).Should().Be(property.GetValue(expected), $"{expected.QueueName}.{property.Name}");
            }
        }

        const string azureConnection = "Endpoint=sb://x.servicebus.windows.net/;SharedAccessKeyName=a;SharedAccessKey=b";
        var azure = ApiMessaging.Configuration(azureConnection).AzureServiceBusConfiguration!;
        var osAzure = Identifier.DomainService.Shared.IdentifierConstants.GetMessageConfiguration(azureConnection).AzureServiceBusConfiguration!;
        azure.Queues.Should().Contain(Constants.UilmQueue).And.Contain(Constants.UilmMaintenanceQueue)
            .And.Contain(osAzure.Queues).And.OnlyHaveUniqueItems();
        azure.Topics.Should().Contain(osAzure.Topics).And.OnlyHaveUniqueItems();
    }
}
