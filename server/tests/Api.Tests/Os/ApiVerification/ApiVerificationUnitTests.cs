using System.Reflection;
using Api.Composition.Os;
using Api.Controllers.Os;
using Blocks.Genesis;
using Configuration.DomainService.Captcha.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;

namespace Api.Tests.Os.ApiVerification;

/// <summary>Spec §6.4 and C2: the rule APIs' permissions; §6.5: the captcha refusal's answer.</summary>
public sealed class ApiVerificationUnitTests
{
    [Theory]
    [InlineData(nameof(ApiVerificationRulesController.List), "blocks-os::api-verification::view")]
    [InlineData(nameof(ApiVerificationRulesController.Get), "blocks-os::api-verification::view")]
    [InlineData(nameof(ApiVerificationRulesController.Save), "blocks-os::api-verification::save")]
    [InlineData(nameof(ApiVerificationRulesController.Delete), "blocks-os::api-verification::delete")]
    public void Each_rule_api_needs_its_own_api_verification_permission(string action, string permission)
    {
        var method = typeof(ApiVerificationRulesController).GetMethod(action)!;

        method.GetCustomAttributes<ProtectedEndPointAttribute>().Select(a => a.ResourceName).Should().Equal(permission);
        permission.Should().NotStartWith("blocks-iam", "the permissions of blocks-iam do not open these APIs");
    }

    [Fact]
    public void The_rule_apis_have_no_route_name_so_the_shared_check_never_applies_to_them()
    {
        typeof(ApiVerificationRulesController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>())
            .Should().OnlyContain(a => a.Name == null);
    }

    [Fact]
    public void The_captcha_controller_answers_the_refusal()
    {
        typeof(CaptchaConfigController).GetCustomAttribute<CaptchaRequiredByApiRulesFilterAttribute>().Should().NotBeNull();
    }

    private static ExceptionContext ContextFor(Exception exception) =>
        new(new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), [])
        {
            Exception = exception,
        };

    [Fact]
    public void A_captcha_change_refused_for_api_rules_is_409_with_the_code_and_count()
    {
        var context = ContextFor(new CaptchaRequiredByApiRulesException(3));

        new CaptchaRequiredByApiRulesFilterAttribute().OnException(context);

        context.ExceptionHandled.Should().BeTrue();
        var result = context.Result.Should().BeOfType<ObjectResult>().Subject;
        result.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        var body = result.Value.Should().BeOfType<BaseResponse>().Subject;
        body.IsSuccess.Should().BeFalse();
        body.Errors.Should().BeEquivalentTo(new Dictionary<string, string> { ["code"] = "captcha_required_by_api_rules", ["count"] = "3" });
    }

    [Fact]
    public void Other_exceptions_are_left_alone()
    {
        var context = ContextFor(new InvalidOperationException("x"));

        new CaptchaRequiredByApiRulesFilterAttribute().OnException(context);

        context.ExceptionHandled.Should().BeFalse();
        context.Result.Should().BeNull();
    }
}
