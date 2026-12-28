using System.Text.Json;
using Configuration.DomainService.Mail.RequestModel;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Os.Controllers
{
    /// <summary>
    /// Mail/Save through MVC's own model validation, which [ApiController] runs before the action. A project's copy of
    /// the platform record holds no host (the platform's transport stays in the root tenant), so the console's sender
    /// name dialog sends <c>host: null</c>; a non-nullable <c>Host</c> answered that with an automatic 400.
    /// </summary>
    public class MailSaveModelValidationTests
    {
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
        public void SenderNameOfThePlatformRecord_WithoutHost_PassesModelValidation()
        {
            // The body the console's "edit default sender name" dialog sends for such a record.
            const string body = """
                {"configurationId":"cfg-1","configurationName":"Default","host":null,"port":0,"enableSSL":false,
                 "senderName":"Contoso Mailer","senderAddress":"noreply@example.com","isInbound":false,"provider":0,
                 "authenticationType":0,"securityMode":0}
                """;
            var request = JsonSerializer.Deserialize<MailConfiguration>(body, JsonSerializerOptions.Web)!;

            var context = Validate(request);

            context.ModelState.IsValid.Should().BeTrue(
                string.Join("; ", context.ModelState.Where(e => e.Value!.Errors.Count > 0)
                    .Select(e => $"{e.Key}: {e.Value!.Errors[0].ErrorMessage}")));
        }
    }
}
