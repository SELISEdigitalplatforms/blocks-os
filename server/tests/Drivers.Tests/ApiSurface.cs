using System.Reflection;
using System.Text;

namespace Drivers.Tests;

/// <summary>
/// A text description of an assembly's public API: one line per exported type (kind, base type, interfaces) and per
/// public or protected member (static, abstract or virtual, parameter types and names, return type, constant values).
/// It is written against the reflection abstractions only, so the same code describes a loaded assembly (this test)
/// and the 4.2.0 dlls of <c>SeliseBlocks.StorageDriver.OS</c> loaded through a MetadataLoadContext (the baseline files).
/// </summary>
public static class ApiSurface
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
        | BindingFlags.Static | BindingFlags.DeclaredOnly;

    public static SortedSet<string> Describe(Assembly assembly)
    {
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in assembly.GetExportedTypes())
        {
            lines.Add(TypeLine(type));
            foreach (var member in type.GetMembers(All))
            {
                var line = MemberLine(type, member);
                if (line is not null)
                    lines.Add(line);
            }
        }

        return lines;
    }

    private static string TypeLine(Type type)
    {
        var kind = type.IsEnum ? "enum" : type.IsInterface ? "interface" : type.IsValueType ? "struct"
            : type.IsAbstract && type.IsSealed ? "static class" : type.IsAbstract ? "abstract class"
            : type.IsSealed ? "sealed class" : "class";
        var text = new StringBuilder($"T {kind} {Name(type)}");
        var baseType = type.BaseType;
        if (baseType is not null && baseType.FullName is not ("System.Object" or "System.ValueType" or "System.Enum"))
            text.Append(" : ").Append(Name(baseType));
        var interfaces = type.GetInterfaces().Select(Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (interfaces.Count > 0)
            text.Append(" <- ").Append(string.Join(", ", interfaces));
        return text.ToString();
    }

    private static string? MemberLine(Type owner, MemberInfo member)
    {
        switch (member)
        {
            case FieldInfo f when f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly:
                if (f.Name.Contains('<', StringComparison.Ordinal))
                    return null;
                var value = f.IsLiteral ? " = " + Convert.ToString(f.GetRawConstantValue(), System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
                return $"F {(f.IsStatic ? "static " : string.Empty)}{Name(owner)}.{f.Name}:{Name(f.FieldType)}{value}";
            case MethodBase m when (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly) && !m.Name.Contains('<', StringComparison.Ordinal):
                var modifiers = (m.IsStatic ? "static " : string.Empty)
                    + (m.IsAbstract ? "abstract " : m.IsVirtual && !m.IsFinal ? "virtual " : string.Empty);
                var generics = m.IsGenericMethodDefinition ? "<" + string.Join(",", m.GetGenericArguments().Select(a => a.Name)) + ">" : string.Empty;
                var parameters = string.Join(", ", m.GetParameters().Select(p => $"{Name(p.ParameterType)} {p.Name}{(p.IsOptional ? " [opt]" : string.Empty)}"));
                var returns = m is MethodInfo mi ? Name(mi.ReturnType) : "ctor";
                return $"M {modifiers}{Name(owner)}.{m.Name}{generics}({parameters}) -> {returns}";
            default:
                return null;
        }
    }

    private static string Name(Type type)
    {
        if (type.IsByRef)
            return Name(type.GetElementType()!) + "&";
        if (type.IsArray)
            return Name(type.GetElementType()!) + "[]";
        if (type.IsGenericParameter)
            return type.Name;
        var name = (type.FullName ?? type.Name);
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        if (type.IsGenericType && tick >= 0)
        {
            var args = type.GetGenericArguments().Select(Name);
            // Nested generic types keep their declaring part of the name before the backtick.
            name = name[..tick] + "<" + string.Join(",", args) + ">";
        }

        return name.Replace('+', '.');
    }
}
