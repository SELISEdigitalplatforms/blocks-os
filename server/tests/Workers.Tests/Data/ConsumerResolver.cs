using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Workers.Tests.DataHost;

/// <summary>
/// Resolves a consumer from a host's own registrations, faking (recursive mocks) the interfaces Genesis's
/// <c>ConfigureWorker</c> provides in production; as in Os.ConsumerTableTests.
/// </summary>
internal static class ConsumerResolver
{
    internal static object ResolveFakingMissing(IServiceCollection services, Type serviceType)
    {
        const string prefix = "Unable to resolve service for type '";
        var faked = new List<Type>();
        for (var attempt = 0; attempt < 80; attempt++)
        {
            using var provider = services.BuildServiceProvider();
            try
            {
                return provider.GetRequiredService(serviceType);
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith(prefix, StringComparison.Ordinal))
            {
                var name = ex.Message[prefix.Length..];
                name = name[..name.IndexOf('\'', StringComparison.Ordinal)];
                var missing = AppDomain.CurrentDomain.GetAssemblies()
                    .SelectMany(Types)
                    .FirstOrDefault(t => t.ToString() == name);
                if (missing is null || !missing.IsInterface || faked.Contains(missing))
                {
                    throw;
                }

                faked.Add(missing);
                // Recursive mocks: a fake database provider hands out fake databases and collections.
                var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(missing))!;
                mock.DefaultValue = DefaultValue.Mock;
                var fake = mock.Object;
                services.AddSingleton(missing, fake);
            }
        }

        throw new InvalidOperationException("Too many missing services faked: " + string.Join(", ", faked));
    }

    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }
}
