using System.Reflection;
using Blocks.Genesis;
using Api.Controllers.Os;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;

namespace Api.Tests.Os.Controllers
{
    /// <summary>blocks-os#736 C10: deleting across organizations needs mail-template::delete, like DeleteTemplate.</summary>
    public class MailControllerDeleteAcrossPermissionTests
    {
        [Fact]
        public void DeleteTemplateAcrossOrganizations_IsAPostProtectedByDelete()
        {
            var action = typeof(MailController).GetMethod(nameof(MailController.DeleteTemplateAcrossOrganizations))!;

            action.GetCustomAttribute<ProtectedEndPointAttribute>()?.ResourceName.Should().Be("blocks-os::mail-template::delete");
            action.GetCustomAttribute<HttpPostAttribute>().Should().NotBeNull();
        }
    }
}
