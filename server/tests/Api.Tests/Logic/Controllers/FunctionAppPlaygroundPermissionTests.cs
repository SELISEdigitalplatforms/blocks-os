using System.Reflection;
using Api.Controllers.Logic;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Routing;

namespace Api.Tests.Logic.Controllers
{
    /// <summary>Playground: reads need function::read, every write and send needs function::manage.</summary>
    public class FunctionAppPlaygroundPermissionTests
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";

        private static IEnumerable<MethodInfo> Actions() =>
            typeof(FunctionAppPlaygroundController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        private static string? Permission(MethodInfo action) =>
            action.CustomAttributes.SingleOrDefault(a => a.AttributeType.Name == "ProtectedEndPointAttribute")?.ConstructorArguments[0].Value as string;

        [Fact]
        public void EveryAction_IsProtected_GetNeedsRead_AndWritesNeedManage()
        {
            var actions = Actions().ToList();
            actions.Should().NotBeEmpty();
            foreach (var action in actions)
            {
                var method = action.GetCustomAttributes().OfType<HttpMethodAttribute>().Single().HttpMethods.Single();
                Permission(action).Should().Be(method == "GET" ? Read : Manage, because: action.Name);
            }
        }
    }
}
