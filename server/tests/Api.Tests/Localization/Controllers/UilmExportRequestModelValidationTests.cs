using FluentAssertions;
using Localization.DomainService.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Localization.Controllers
{
    /// <summary>
    /// POST /Key/UilmExport through MVC's own model validation: with nullable reference types on, a non-nullable
    /// property is an implicit [Required], and [ApiController] answers a missing one with an automatic 400 before the
    /// action runs. The Export keys dialog sends no appIds for all modules and never sends referenceFileId or
    /// callerTenantId, so those (and languages) must be optional on the request.
    /// </summary>
    public class UilmExportRequestModelValidationTests
    {
        private static readonly System.Text.Json.JsonSerializerOptions _webJson = new(System.Text.Json.JsonSerializerDefaults.Web);

        private static ActionContext Validate(object model)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddControllers();
            var provider = services.BuildServiceProvider();

            var context = new ActionContext(new DefaultHttpContext { RequestServices = provider }, new RouteData(), new ActionDescriptor());
            provider.GetRequiredService<IObjectModelValidator>().Validate(context, validationState: null, prefix: string.Empty, model);
            return context;
        }

        [Fact]
        public void AnAllModulesExportFromTheDialogPassesModelValidation()
        {
            var json = "{\"outputType\":0,\"messageCoRelationId\":\"6b7107d0-9196-4c50-ad0b-6b4ca8cd53ef\",\"languages\":[]}";
            var request = System.Text.Json.JsonSerializer.Deserialize<UilmExportRequest>(json, _webJson)!;

            var context = Validate(request);

            context.ModelState.IsValid.Should().BeTrue(
                string.Join("; ", context.ModelState.Where(e => e.Value!.Errors.Count > 0).Select(e => e.Key)));
            request.AppIds.Should().BeNull();
            request.ReferenceFileId.Should().BeNull();
            request.CallerTenantId.Should().BeNull();
        }

        [Fact]
        public void AnExportWithoutLanguagesPassesModelValidation()
        {
            var context = Validate(new UilmExportRequest { MessageCoRelationId = "c-1" });

            context.ModelState.IsValid.Should().BeTrue(
                string.Join("; ", context.ModelState.Where(e => e.Value!.Errors.Count > 0).Select(e => e.Key)));
        }
    }
}
